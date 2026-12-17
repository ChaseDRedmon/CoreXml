using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace System.Text.Xml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) reader
/// with SIMD boundary scanning, strict RFC 2392 <c>Content-ID</c> validation, resource quotas,
/// and automatic <see cref="FileOptions.DeleteOnClose"/> temp-file spill for large binary attachments.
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
        _resolver.Dispose();
    }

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
            throw new XmlProcessingException($"Expected 'multipart/related' MTOM Content-Type; found '{mediaType.ToString()}'.");

        string? boundary = null;
        string? start = null;
        string? startInfo = null;
        string? typeParam = null;

        int pos = semi >= 0 ? semi + 1 : span.Length;
        while (pos < span.Length)
        {
            while (pos < span.Length && (char.IsWhiteSpace(span[pos]) || span[pos] == ';')) pos++;
            if (pos >= span.Length) break;

            int eq = span[pos..].IndexOf('=');
            if (eq < 0) break;
            ReadOnlySpan<char> key = span.Slice(pos, eq).Trim();
            pos += eq + 1;
            while (pos < span.Length && char.IsWhiteSpace(span[pos])) pos++;
            if (pos >= span.Length) break;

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
                val = sb.ToString();
            }
            else
            {
                int nextSemi = span[pos..].IndexOf(';');
                ReadOnlySpan<char> rawVal = nextSemi >= 0 ? span.Slice(pos, nextSemi) : span[pos..];
                val = rawVal.Trim().ToString();
                pos += nextSemi >= 0 ? nextSemi + 1 : span.Length - pos;
            }

            if (key.Equals("boundary", StringComparison.OrdinalIgnoreCase)) boundary = val;
            else if (key.Equals("start", StringComparison.OrdinalIgnoreCase)) start = val;
            else if (key.Equals("start-info", StringComparison.OrdinalIgnoreCase)) startInfo = val;
            else if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) typeParam = val;
        }

        if (string.IsNullOrEmpty(boundary) || boundary.Length > 256 || boundary.AsSpan().IndexOfAny('\r', '\n') >= 0)
            throw new XmlProcessingException("MTOM Content-Type header requires a valid 'boundary' parameter.");

        if (typeParam is not null && !string.Equals(typeParam, XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException($"MTOM Content-Type 'type' parameter must be '{XmlXopConstants.XopMediaType}'; found '{typeParam}'.");

        string? normalizedStart = start is not null ? XmlXopCid.NormalizeHeaderContentId(start) : null;
        return new ParsedContentType(boundary, normalizedStart, startInfo);
    }

    private static XmlMtomPackageReader ParseParts(Stream input, ParsedContentType ct, XmlXopLimits limits)
    {
        byte[] dashBoundary = Encoding.ASCII.GetBytes("--" + ct.Boundary);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(ScanBufferSize, dashBoundary.Length * 4 + 1024));
        var resolver = new PackageXopResolver();
        try
        {
            int filled = 0;
            bool eof = false;

            int EnsureFilled(int minBytes)
            {
                while (filled < minBytes && !eof)
                {
                    int n = input.Read(buffer, filled, buffer.Length - filled);
                    if (n == 0) eof = true;
                    else filled += n;
                }
                return filled;
            }

            void Consume(int count)
            {
                if (count <= 0) return;
                int rem = filled - count;
                if (rem > 0) Buffer.BlockCopy(buffer, count, buffer, 0, rem);
                filled = rem;
            }

            // 1. Skip preamble to first "--boundary"
            bool foundFirst = false;
            int preambleScanned = 0;
            while (!foundFirst)
            {
                EnsureFilled(dashBoundary.Length + 4);
                int idx = buffer.AsSpan(0, filled).IndexOf(dashBoundary);
                if (idx >= 0)
                {
                    Consume(idx + dashBoundary.Length);
                    foundFirst = true;
                    break;
                }
                if (eof)
                    throw new XmlProcessingException("MTOM package does not contain the declared MIME boundary.");
                int keep = dashBoundary.Length - 1;
                int drop = filled - keep;
                if (drop > 0)
                {
                    preambleScanned += drop;
                    if (preambleScanned > limits.MaxHeaderBytes * 4)
                        throw new XmlProcessingException("MTOM preamble exceeds permitted scan limit.");
                    Consume(drop);
                }
            }

            byte[]? rootXml = null;
            string? rootCid = null;
            int partCount = 0;
            long totalAttachmentBytes = 0;

            while (true)
            {
                // Check for closing "--" or CRLF/LF after boundary
                EnsureFilled(4);
                if (filled >= 2 && buffer[0] == (byte)'-' && buffer[1] == (byte)'-')
                    break;

                ConsumeBoundaryLineBreak(buffer, ref filled, EnsureFilled, Consume, limits.MaxHeaderBytes);

                partCount++;
                if (partCount > limits.MaxParts)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM package exceeds MaxParts limit ({limits.MaxParts})."));

                PartHeaders headers = ReadPartHeaders(buffer, ref filled, ref eof, EnsureFilled, Consume, limits.MaxHeaderBytes);

                bool isRootPart = rootXml is null &&
                    (ct.StartContentId is null || string.Equals(headers.ContentId, ct.StartContentId, StringComparison.Ordinal));

                PartAccumulator acc = isRootPart
                    ? PartAccumulator.ForRoot(limits.MaxRootXmlBytes)
                    : PartAccumulator.ForAttachment(limits.MaxPartBytes, limits.MaxInMemoryPartBytes);

                bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                long maxDecodedForPart = isRootPart ? limits.MaxRootXmlBytes : limits.MaxPartBytes;
                long maxTotalForPart = isRootPart ? long.MaxValue : limits.MaxTotalAttachmentBytes;
                long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                    ? long.MaxValue
                    : (maxDecodedForPart * 2) + 4096;
                long rawEncodedBytes = 0;
                using Utf8XmlBase64Decoder? b64Decoder = isBase64
                    ? new Utf8XmlBase64Decoder(maxDecodedForPart)
                    : null;
                Utf8XmlBase64DecodedHandler? b64Sink = b64Decoder is not null
                    ? decoded => acc.Write(decoded, ref totalAttachmentBytes, maxTotalForPart)
                    : null;

                try
                {
                    bool foundBoundary = false;
                    while (!foundBoundary)
                    {
                        EnsureFilled(dashBoundary.Length + 4);
                        int bIdx = buffer.AsSpan(0, filled).IndexOf(dashBoundary);
                        if (bIdx >= 0)
                        {
                            // Strip preceding CRLF or LF belonging to the boundary delimiter per RFC 2046 §5.1.1
                            int bodyEnd = bIdx;
                            if (bodyEnd >= 2 && buffer[bodyEnd - 2] == (byte)'\r' && buffer[bodyEnd - 1] == (byte)'\n')
                                bodyEnd -= 2;
                            else if (bodyEnd >= 1 && buffer[bodyEnd - 1] == (byte)'\n')
                                bodyEnd -= 1;

                            if (bodyEnd > 0)
                            {
                                ReadOnlySpan<byte> slice = buffer.AsSpan(0, bodyEnd);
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

                            Consume(bIdx + dashBoundary.Length);
                            foundBoundary = true;
                            break;
                        }

                        if (eof)
                            throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary in MTOM package.");

                        // Keep enough tail bytes so a split "\r\n--boundary" is never cut
                        int keep = dashBoundary.Length + 2;
                        int safe = filled - keep;
                        if (safe > 0)
                        {
                            ReadOnlySpan<byte> slice = buffer.AsSpan(0, safe);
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
                            Consume(safe);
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
                            FileStream spilled = acc.DetachSpilledFile(out long len);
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
            resolver.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async ValueTask<XmlMtomPackageReader> ParsePartsAsync(
        Stream input,
        ParsedContentType ct,
        XmlXopLimits limits,
        CancellationToken cancellationToken)
    {
        byte[] dashBoundary = Encoding.ASCII.GetBytes("--" + ct.Boundary);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(ScanBufferSize, dashBoundary.Length * 4 + 1024));
        var resolver = new PackageXopResolver();
        try
        {
            int filled = 0;
            bool eof = false;

            async ValueTask<int> EnsureFilledAsync(int minBytes)
            {
                while (filled < minBytes && !eof)
                {
                    int n = await input.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), cancellationToken).ConfigureAwait(false);
                    if (n == 0) eof = true;
                    else filled += n;
                }
                return filled;
            }

            void Consume(int count)
            {
                if (count <= 0) return;
                int rem = filled - count;
                if (rem > 0) Buffer.BlockCopy(buffer, count, buffer, 0, rem);
                filled = rem;
            }

            bool foundFirst = false;
            int preambleScanned = 0;
            while (!foundFirst)
            {
                await EnsureFilledAsync(dashBoundary.Length + 4).ConfigureAwait(false);
                int idx = buffer.AsSpan(0, filled).IndexOf(dashBoundary);
                if (idx >= 0)
                {
                    Consume(idx + dashBoundary.Length);
                    foundFirst = true;
                    break;
                }
                if (eof)
                    throw new XmlProcessingException("MTOM package does not contain the declared MIME boundary.");
                int keep = dashBoundary.Length - 1;
                int drop = filled - keep;
                if (drop > 0)
                {
                    preambleScanned += drop;
                    if (preambleScanned > limits.MaxHeaderBytes * 4)
                        throw new XmlProcessingException("MTOM preamble exceeds permitted scan limit.");
                    Consume(drop);
                }
            }

            byte[]? rootXml = null;
            string? rootCid = null;
            int partCount = 0;
            long totalAttachmentBytes = 0;

            while (true)
            {
                await EnsureFilledAsync(4).ConfigureAwait(false);
                if (filled >= 2 && buffer[0] == (byte)'-' && buffer[1] == (byte)'-')
                    break;

                // Skip optional bounded whitespace padding and CRLF/LF
                int paddingSkipped = 0;
                while (true)
                {
                    if (filled == 0)
                        await EnsureFilledAsync(2).ConfigureAwait(false);
                    if (filled == 0)
                        throw new XmlProcessingException("Unexpected end of stream after MIME boundary.");
                    byte b = buffer[0];
                    if (b is (byte)' ' or (byte)'\t')
                    {
                        paddingSkipped++;
                        if (paddingSkipped > limits.MaxHeaderBytes)
                            throw new XmlProcessingException("MTOM boundary transport padding exceeds MaxHeaderBytes limit.");
                        Consume(1);
                        continue;
                    }
                    if (b == (byte)'\r')
                    {
                        await EnsureFilledAsync(2).ConfigureAwait(false);
                        if (filled >= 2 && buffer[1] == (byte)'\n') Consume(2);
                        else Consume(1);
                        break;
                    }
                    if (b == (byte)'\n')
                    {
                        Consume(1);
                        break;
                    }
                    throw new XmlProcessingException("Expected line break after MIME boundary.");
                }

                partCount++;
                if (partCount > limits.MaxParts)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM package exceeds MaxParts limit ({limits.MaxParts})."));

                // Read headers async
                var headerMs = new MemoryStream(256);
                while (true)
                {
                    if (filled < 4)
                        await EnsureFilledAsync(4).ConfigureAwait(false);
                    int endPos = FindHeaderTerminator(buffer.AsSpan(0, filled), allowEmptyHeader: headerMs.Length == 0, out int termLen);
                    if (endPos >= 0)
                    {
                        if (headerMs.Length + endPos > limits.MaxHeaderBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM part headers exceed MaxHeaderBytes limit ({limits.MaxHeaderBytes})."));
                        if (endPos > 0) headerMs.Write(buffer, 0, endPos);
                        Consume(endPos + termLen);
                        break;
                    }
                    if (eof)
                        throw new XmlProcessingException("Unexpected end of stream inside MIME part headers.");
                    int safe = Math.Max(0, filled - 3);
                    if (safe > 0)
                    {
                        if (headerMs.Length + safe > limits.MaxHeaderBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM part headers exceed MaxHeaderBytes limit ({limits.MaxHeaderBytes})."));
                        headerMs.Write(buffer, 0, safe);
                        Consume(safe);
                    }
                    await EnsureFilledAsync(Math.Min(buffer.Length, Math.Max(4, filled + 1))).ConfigureAwait(false);
                }
                PartHeaders headers = ParseHeaderBlock(headerMs.TryGetBuffer(out ArraySegment<byte> hSeg) ? hSeg.AsSpan() : headerMs.ToArray());

                bool isRootPart = rootXml is null &&
                    (ct.StartContentId is null || string.Equals(headers.ContentId, ct.StartContentId, StringComparison.Ordinal));

                PartAccumulator acc = isRootPart
                    ? PartAccumulator.ForRoot(limits.MaxRootXmlBytes)
                    : PartAccumulator.ForAttachment(limits.MaxPartBytes, limits.MaxInMemoryPartBytes);

                bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                long maxDecodedForPart = isRootPart ? limits.MaxRootXmlBytes : limits.MaxPartBytes;
                long maxTotalForPart = isRootPart ? long.MaxValue : limits.MaxTotalAttachmentBytes;
                long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                    ? long.MaxValue
                    : (maxDecodedForPart * 2) + 4096;
                long rawEncodedBytes = 0;
                using Utf8XmlBase64Decoder? b64Decoder = isBase64
                    ? new Utf8XmlBase64Decoder(maxDecodedForPart)
                    : null;
                Func<ReadOnlyMemory<byte>, ValueTask>? b64AsyncSink = b64Decoder is not null
                    ? async decoded => totalAttachmentBytes = await acc.WriteAsync(decoded, totalAttachmentBytes, maxTotalForPart, cancellationToken).ConfigureAwait(false)
                    : null;

                try
                {
                    bool foundBoundary = false;
                    while (!foundBoundary)
                    {
                        await EnsureFilledAsync(dashBoundary.Length + 4).ConfigureAwait(false);
                        int bIdx = buffer.AsSpan(0, filled).IndexOf(dashBoundary);
                        if (bIdx >= 0)
                        {
                            int bodyEnd = bIdx;
                            if (bodyEnd >= 2 && buffer[bodyEnd - 2] == (byte)'\r' && buffer[bodyEnd - 1] == (byte)'\n')
                                bodyEnd -= 2;
                            else if (bodyEnd >= 1 && buffer[bodyEnd - 1] == (byte)'\n')
                                bodyEnd -= 1;

                            if (bodyEnd > 0)
                            {
                                ReadOnlyMemory<byte> slice = buffer.AsMemory(0, bodyEnd);
                                if (b64Decoder is not null)
                                {
                                    rawEncodedBytes += slice.Length;
                                    if (rawEncodedBytes > maxEncodedForPart)
                                        throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                                    await b64Decoder.DecodeAsync(slice, b64AsyncSink!, cancellationToken).ConfigureAwait(false);
                                }
                                else
                                {
                                    totalAttachmentBytes = await acc.WriteAsync(slice, totalAttachmentBytes, maxTotalForPart, cancellationToken).ConfigureAwait(false);
                                }
                            }

                            Consume(bIdx + dashBoundary.Length);
                            foundBoundary = true;
                            break;
                        }

                        if (eof)
                            throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary in MTOM package.");

                        int keep = dashBoundary.Length + 2;
                        int safe = filled - keep;
                        if (safe > 0)
                        {
                            ReadOnlyMemory<byte> slice = buffer.AsMemory(0, safe);
                            if (b64Decoder is not null)
                            {
                                rawEncodedBytes += slice.Length;
                                if (rawEncodedBytes > maxEncodedForPart)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                                await b64Decoder.DecodeAsync(slice, b64AsyncSink!, cancellationToken).ConfigureAwait(false);
                            }
                            else
                            {
                                totalAttachmentBytes = await acc.WriteAsync(slice, totalAttachmentBytes, maxTotalForPart, cancellationToken).ConfigureAwait(false);
                            }
                            Consume(safe);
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
                            await acc.FlushSpilledAsync(cancellationToken).ConfigureAwait(false);
                            FileStream spilled = acc.DetachSpilledFile(out long len, flushSync: false);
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
            resolver.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ConsumeBoundaryLineBreak(byte[] buffer, ref int filled, Func<int, int> ensureFilled, Action<int> consume, int maxPaddingBytes)
    {
        int paddingSkipped = 0;
        while (true)
        {
            if (filled == 0) ensureFilled(2);
            if (filled == 0)
                throw new XmlProcessingException("Unexpected end of stream after MIME boundary.");
            byte b = buffer[0];
            if (b is (byte)' ' or (byte)'\t')
            {
                paddingSkipped++;
                if (paddingSkipped > maxPaddingBytes)
                    throw new XmlProcessingException("MTOM boundary transport padding exceeds MaxHeaderBytes limit.");
                consume(1);
                continue;
            }
            if (b == (byte)'\r')
            {
                ensureFilled(2);
                if (filled >= 2 && buffer[1] == (byte)'\n') consume(2);
                else consume(1);
                return;
            }
            if (b == (byte)'\n')
            {
                consume(1);
                return;
            }
            throw new XmlProcessingException("Expected line break after MIME boundary.");
        }
    }

    private static PartHeaders ReadPartHeaders(
        byte[] buffer,
        ref int filled,
        ref bool eof,
        Func<int, int> ensureFilled,
        Action<int> consume,
        int maxHeaderBytes)
    {
        var headerMs = new MemoryStream(256);
        while (true)
        {
            if (filled < 4)
                ensureFilled(4);
            int endPos = FindHeaderTerminator(buffer.AsSpan(0, filled), allowEmptyHeader: headerMs.Length == 0, out int termLen);
            if (endPos >= 0)
            {
                if (headerMs.Length + endPos > maxHeaderBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM part headers exceed MaxHeaderBytes limit ({maxHeaderBytes})."));
                if (endPos > 0) headerMs.Write(buffer, 0, endPos);
                consume(endPos + termLen);
                break;
            }
            if (eof)
                throw new XmlProcessingException("Unexpected end of stream inside MIME part headers.");
            int safe = Math.Max(0, filled - 3);
            if (safe > 0)
            {
                if (headerMs.Length + safe > maxHeaderBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM part headers exceed MaxHeaderBytes limit ({maxHeaderBytes})."));
                headerMs.Write(buffer, 0, safe);
                consume(safe);
            }
            ensureFilled(Math.Min(buffer.Length, Math.Max(4, filled + 1)));
        }
        return ParseHeaderBlock(headerMs.TryGetBuffer(out ArraySegment<byte> seg) ? seg.AsSpan() : headerMs.ToArray());
    }

    private static int FindHeaderTerminator(ReadOnlySpan<byte> span, bool allowEmptyHeader, out int termLen)
    {
        if (allowEmptyHeader)
        {
            if (span.Length >= 2 && span[0] == (byte)'\r' && span[1] == (byte)'\n') { termLen = 2; return 0; }
            if (span.Length >= 1 && span[0] == (byte)'\n') { termLen = 1; return 0; }
        }

        int crlf = span.IndexOf("\r\n\r\n"u8);
        int lflf = span.IndexOf("\n\n"u8);
        if (crlf >= 0 && (lflf < 0 || crlf < lflf))
        {
            termLen = 4;
            return crlf;
        }
        if (lflf >= 0)
        {
            termLen = 2;
            return lflf;
        }
        termLen = 0;
        return -1;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct PartHeaders(string? contentId, string? transferEncoding)
    {
        public readonly string? ContentId = contentId;
        public readonly string? TransferEncoding = transferEncoding;
    }

    private static PartHeaders ParseHeaderBlock(ReadOnlySpan<byte> headerBytes)
    {
        string text = Encoding.ASCII.GetString(headerBytes);
        string? contentId = null;
        string? transferEncoding = null;

        // Unfold RFC 2822 header continuation lines (lines beginning with SP or HTAB).
        var unfolded = new List<string>();
        int pos = 0;
        while (pos < text.Length)
        {
            int lineEnd = text.AsSpan(pos).IndexOf('\n');
            ReadOnlySpan<char> line = lineEnd >= 0 ? text.AsSpan(pos, lineEnd) : text.AsSpan(pos);
            pos = lineEnd >= 0 ? pos + lineEnd + 1 : text.Length;
            if (!line.IsEmpty && line[^1] == '\r')
                line = line[..^1];
            if (line.IsEmpty) continue;

            if (line[0] is ' ' or '\t')
            {
                if (unfolded.Count == 0)
                    throw new XmlProcessingException("Malformed MIME part header continuation line.");
                unfolded[^1] = string.Concat(unfolded[^1], " ", line.Trim().ToString());
            }
            else
            {
                unfolded.Add(line.ToString());
            }
        }

        for (int i = 0; i < unfolded.Count; i++)
        {
            ReadOnlySpan<char> line = unfolded[i].AsSpan();
            int colon = line.IndexOf(':');
            if (colon <= 0)
                throw new XmlProcessingException("Malformed MIME part header line.");

            ReadOnlySpan<char> name = line[..colon].Trim();
            ReadOnlySpan<char> value = line[(colon + 1)..].Trim();

            if (name.Equals("Content-ID", StringComparison.OrdinalIgnoreCase))
            {
                if (contentId is not null)
                    throw new XmlProcessingException("Duplicate Content-ID header on a single MIME part.");
                contentId = XmlXopCid.NormalizeHeaderContentId(value.ToString());
            }
            else if (name.Equals("Content-Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                string enc = value.ToString();
                if (!string.Equals(enc, "binary", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enc, "8bit", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enc, "7bit", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enc, "base64", StringComparison.OrdinalIgnoreCase))
                {
                    throw new XmlProcessingException($"Unsupported MIME Content-Transfer-Encoding '{enc}'.");
                }
                transferEncoding = enc;
            }
        }

        return new PartHeaders(contentId, transferEncoding);
    }

    private sealed class PartAccumulator : IDisposable
    {
        private readonly long _maxPartBytes;
        private readonly int _spillThreshold;
        private readonly bool _allowSpill;
        private MemoryStream? _mem;
        private FileStream? _file;
        private long _length;

        private PartAccumulator(long maxPartBytes, int spillThreshold, bool allowSpill)
        {
            _maxPartBytes = maxPartBytes;
            _spillThreshold = spillThreshold;
            _allowSpill = allowSpill;
            _mem = new MemoryStream();
        }

        public static PartAccumulator ForRoot(int maxRootBytes) => new(maxRootBytes, maxRootBytes, allowSpill: false);
        public static PartAccumulator ForAttachment(long maxPartBytes, int spillThreshold) => new(maxPartBytes, spillThreshold, allowSpill: true);

        public bool IsSpilled => _file is not null;

        public void Write(ReadOnlySpan<byte> data, ref long totalAttachmentBytes, long maxTotalAttachmentBytes)
        {
            _length += data.Length;
            if (_length > _maxPartBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME part exceeds size limit ({_maxPartBytes} bytes)."));
            if (_allowSpill)
            {
                totalAttachmentBytes += data.Length;
                if (totalAttachmentBytes > maxTotalAttachmentBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalAttachmentBytes})."));
            }

            if (_file is null && _allowSpill && _length > _spillThreshold)
            {
                _file = CreateSpillFile();
                if (_mem is not null && _mem.Length > 0)
                {
                    _mem.Position = 0;
                    _mem.CopyTo(_file);
                }
                _mem?.Dispose();
                _mem = null;
            }

            if (_file is not null)
                _file.Write(data);
            else
                _mem!.Write(data);
        }

        public async ValueTask<long> WriteAsync(ReadOnlyMemory<byte> data, long totalAttachmentBytes, long maxTotalAttachmentBytes, CancellationToken cancellationToken)
        {
            _length += data.Length;
            if (_length > _maxPartBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME part exceeds size limit ({_maxPartBytes} bytes)."));
            if (_allowSpill)
            {
                totalAttachmentBytes += data.Length;
                if (totalAttachmentBytes > maxTotalAttachmentBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalAttachmentBytes})."));
            }

            if (_file is null && _allowSpill && _length > _spillThreshold)
            {
                _file = CreateSpillFile();
                if (_mem is not null && _mem.Length > 0)
                {
                    _mem.Position = 0;
                    await _mem.CopyToAsync(_file, cancellationToken).ConfigureAwait(false);
                }
                _mem?.Dispose();
                _mem = null;
            }

            if (_file is not null)
                await _file.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            else
                _mem!.Write(data.Span);

            return totalAttachmentBytes;
        }

        private static FileStream CreateSpillFile()
        {
            string tempPath = Path.Combine(Path.GetTempPath(), string.Create(CultureInfo.InvariantCulture, $"stx-mtom-{Guid.NewGuid():N}.tmp"));
            return new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.DeleteOnClose | FileOptions.SequentialScan | FileOptions.Asynchronous);
        }

        public byte[] ToMemoryBytes() => _mem!.ToArray();

        public Task FlushSpilledAsync(CancellationToken cancellationToken) =>
            _file is not null ? _file.FlushAsync(cancellationToken) : Task.CompletedTask;

        public FileStream DetachSpilledFile(out long length, bool flushSync = true)
        {
            if (flushSync)
                _file!.Flush();
            FileStream fs = _file!;
            length = _length;
            _file = null;
            return fs;
        }

        public void Dispose()
        {
            _mem?.Dispose();
            _mem = null;
            _file?.Dispose();
            _file = null;
        }
    }

    private sealed class PackageXopResolver : XmlXopResolver, IDisposable
    {
        private readonly Dictionary<string, AttachmentEntry> _entries = new(StringComparer.Ordinal);
        private bool _disposed;

        public sealed class AttachmentEntry(byte[]? memory, FileStream? spilledFile, long length) : IDisposable
        {
            private int _refCount = 1;
            public byte[]? Memory { get; } = memory;
            public FileStream? SpilledFile { get; } = spilledFile;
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
                    SpilledFile?.Dispose();
            }

            public void Dispose() => Release();
        }

        public Dictionary<string, AttachmentEntry>.KeyCollection ContentIds => _entries.Keys;

        public void AddMemoryPart(string contentId, byte[] bytes)
        {
            if (!_entries.TryAdd(contentId, new AttachmentEntry(bytes, spilledFile: null, bytes.Length)))
                throw new XmlProcessingException($"Duplicate MTOM attachment Content-ID '{contentId}'.");
        }

        public void AddSpilledPart(string contentId, FileStream spilledFile, long length)
        {
            if (!_entries.TryAdd(contentId, new AttachmentEntry(memory: null, spilledFile, length)))
            {
                spilledFile.Dispose();
                throw new XmlProcessingException($"Duplicate MTOM attachment Content-ID '{contentId}'.");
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
                    stream = new MemoryStream(entry.Memory, writable: false);
                    return true;
                }
                if (entry.TryAddRef())
                {
                    stream = new SpilledAttachmentReadStream(entry);
                    return true;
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
                bytes = entry.Memory;
                return true;
            }
            bytes = default;
            return false;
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

    private sealed class SpilledAttachmentReadStream(PackageXopResolver.AttachmentEntry entry) : Stream
    {
        private readonly SafeFileHandle _handle = entry.SpilledFile!.SafeFileHandle;
        private readonly long _length = entry.Length;
        private long _position;
        private int _disposed;

        public override bool CanRead => Volatile.Read(ref _disposed) == 0;
        public override bool CanSeek => Volatile.Read(ref _disposed) == 0;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > _length) throw new ArgumentOutOfRangeException(nameof(value));
                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long remaining = _length - _position;
            if (remaining <= 0 || buffer.IsEmpty) return 0;
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int n = RandomAccess.Read(_handle, buffer[..toRead], _position);
            _position += n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long remaining = _length - _position;
            if (remaining <= 0 || buffer.IsEmpty) return 0;
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int n = await RandomAccess.ReadAsync(_handle, buffer[..toRead], _position, cancellationToken).ConfigureAwait(false);
            _position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0 || target > _length)
                throw new ArgumentOutOfRangeException(nameof(offset));
            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                entry.Release();
            }
            base.Dispose(disposing);
        }
    }
}
