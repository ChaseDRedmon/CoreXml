using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) writer
/// that emits the root XOP XML Infoset part directly to the output stream and streams queued binary
/// attachments in pooled 64 KiB chunks without full-payload buffering.
/// </summary>
public sealed class XmlMtomPackageWriter : XmlXopResolver, IDisposable, IAsyncDisposable
{
    private const int CopyBufferSize = 64 * 1024;
    private const string Soap12EnvelopeNamespace = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsaNamespace = "http://www.w3.org/2005/08/addressing";
    private static readonly byte[] s_soap12Suffix = "</s:Body></s:Envelope>"u8.ToArray();

    private readonly XmlMultipartWriter _multipart;
    private readonly XmlXopLimits _limits;
    private readonly List<QueuedAttachment> _attachments = [];
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Owned and returned to caller; closed on Complete or aborted via XmlMultipartWriter.Dispose.")]
    private Stream? _activeRootStream;
    private int _sequence;
    private long _totalDeclaredBytes;
    private bool _rootStarted;
    private bool _completed;
    private bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct QueuedAttachment(string contentId, string contentType, ReadOnlyMemory<byte> memory, Stream? stream)
    {
        public readonly string ContentId = contentId;
        public readonly string ContentType = contentType;
        public readonly ReadOnlyMemory<byte> Memory = memory;
        public readonly Stream? Stream = stream;
    }

    /// <summary>Initializes a new streaming MTOM/XOP package writer targeting <paramref name="output"/>.</summary>
    public XmlMtomPackageWriter(
        Stream output,
        string? startInfo = "application/soap+xml",
        string? boundary = null,
        string? startContentId = null,
        XmlXopLimits? limits = null,
        bool leaveOpen = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("MTOM output stream must be writable.", nameof(output));

        _limits = limits?.Clone() ?? new XmlXopLimits();

        Boundary = string.IsNullOrEmpty(boundary)
            ? XmlMultipartContentType.CreateBoundary("stx-mtom")
            : ValidateBoundary(boundary);

        StartContentId = string.IsNullOrEmpty(startContentId)
            ? "http://tempuri.org/0"
            : XmlXopCid.NormalizeHeaderContentId(startContentId);

        if (string.IsNullOrEmpty(startInfo))
        {
            StartInfo = "application/xml";
        }
        else
        {
            _ = XmlMultipartContentType.ValidateAndGetEscapedQuotedParamLength(startInfo, nameof(startInfo));
            StartInfo = startInfo;
        }

        ContentTypeHeader = XmlMultipartContentType.FormatMultipartRelated(
            Boundary,
            XmlXopConstants.XopMediaType,
            StartContentId,
            StartInfo);

        _multipart = new XmlMultipartWriter(output, Boundary, leaveOpen: leaveOpen, zeroBuffersOnDispose: true);
    }

    /// <summary>
    /// Initializes a new streaming MTOM/XOP package writer configured for SOAP 1.2 envelope wrapping,
    /// formatting <see cref="StartInfo"/> and <see cref="ContentTypeHeader"/> from <paramref name="soapOptions"/>.
    /// </summary>
    /// <param name="output">Writable stream receiving the MTOM/XOP MIME package.</param>
    /// <param name="soapOptions">SOAP 1.2 envelope options used to validate and format <c>start-info</c> and <c>action</c>.</param>
    /// <param name="boundary">Optional RFC 2046 MIME boundary (1..70 chars). Generates a CSPRNG boundary when omitted.</param>
    /// <param name="startContentId">Optional normalized Content-ID for the root XOP XML Infoset part.</param>
    /// <param name="limits">Optional MTOM/XOP resource and security limits.</param>
    /// <param name="leaveOpen">When <see langword="true"/> (default), disposing the writer leaves <paramref name="output"/> open.</param>
    public XmlMtomPackageWriter(
        Stream output,
        XmlMtomSoap12EnvelopeOptions soapOptions,
        string? boundary = null,
        string? startContentId = null,
        XmlXopLimits? limits = null,
        bool leaveOpen = true)
        : this(
            output,
            XmlMtomSoap12EnvelopeOptions.FormatStartInfo((soapOptions ?? throw new ArgumentNullException(nameof(soapOptions))).Action),
            boundary,
            startContentId,
            limits,
            leaveOpen)
    {
    }

    /// <summary>Gets the MIME multipart boundary string.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized Content-ID of the root XOP XML Infoset part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the <c>start-info</c> media type (for example <c>application/soap+xml</c> or <c>text/xml</c>).</summary>
    public string StartInfo { get; }

    /// <summary>Gets the formatted HTTP/MIME <c>Content-Type</c> header value for this MTOM package.</summary>
    public string ContentTypeHeader { get; }

    /// <summary>Gets the number of binary attachments queued so far.</summary>
    public int AttachmentCount => _attachments.Count;

    /// <summary>
    /// Writes the opening MIME boundary and root part headers, returning a writable <see cref="Stream"/>
    /// that streams the root XOP XML Infoset directly into the underlying output stream.
    /// </summary>
    public Stream OpenRootXmlStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");

        Stream rootStream = _multipart.OpenXopRootPartStream(StartInfo, StartContentId, _limits.MaxRootXmlBytes);
        _activeRootStream = rootStream;
        _rootStarted = true;
        return rootStream;
    }

    /// <summary>
    /// Asynchronously writes the opening MIME boundary and root part headers, returning a writable <see cref="Stream"/>
    /// that streams the root XOP XML Infoset directly into the underlying output stream without synchronous I/O.
    /// </summary>
    public async ValueTask<Stream> OpenRootXmlStreamAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");

        Stream rootStream = await _multipart.OpenXopRootPartStreamAsync(StartInfo, StartContentId, _limits.MaxRootXmlBytes, cancellationToken).ConfigureAwait(false);
        _activeRootStream = rootStream;
        _rootStarted = true;
        return rootStream;
    }

    /// <summary>
    /// Opens the root XOP XML Infoset part, writes a streaming SOAP 1.2 envelope prefix
    /// (<c>&lt;s:Envelope&gt;</c>, optional <c>&lt;s:Header&gt;</c>, and <c>&lt;s:Body&gt;</c>), and returns
    /// a writable <see cref="Stream"/> that accepts body inner XML and emits <c>&lt;/s:Body&gt;&lt;/s:Envelope&gt;</c>
    /// on disposal or <see cref="Complete"/>.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <returns>A writable stream targeting the interior of <c>&lt;s:Body&gt;</c>.</returns>
    public Stream OpenSoap12BodyStream(XmlMtomSoap12EnvelopeOptions soapOptions)
    {
        ArgumentNullException.ThrowIfNull(soapOptions);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");

        using XmlPooledBufferWriter prefix = BuildSoap12EnvelopePrefix(soapOptions);
        Stream rootStream = _multipart.OpenXopRootPartStream(StartInfo, StartContentId, _limits.MaxRootXmlBytes);
        try
        {
            if (prefix.WrittenCount > 0)
                rootStream.Write(prefix.WrittenSpan);

            var bodyStream = new Soap12BodyWriteStream(rootStream, soapOptions.StripBodyXmlDeclaration);
            _activeRootStream = bodyStream;
            _rootStarted = true;
            return bodyStream;
        }
        catch
        {
            rootStream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asynchronously opens the root XOP XML Infoset part, writes a streaming SOAP 1.2 envelope prefix,
    /// and returns a writable <see cref="Stream"/> that accepts body inner XML and emits
    /// <c>&lt;/s:Body&gt;&lt;/s:Envelope&gt;</c> on disposal or <see cref="CompleteAsync"/>.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <param name="cancellationToken">Cancellation token for the asynchronous write.</param>
    /// <returns>A writable stream targeting the interior of <c>&lt;s:Body&gt;</c>.</returns>
    public async ValueTask<Stream> OpenSoap12BodyStreamAsync(
        XmlMtomSoap12EnvelopeOptions soapOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(soapOptions);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");
        cancellationToken.ThrowIfCancellationRequested();

        using XmlPooledBufferWriter prefix = BuildSoap12EnvelopePrefix(soapOptions);
        Stream rootStream = await _multipart.OpenXopRootPartStreamAsync(StartInfo, StartContentId, _limits.MaxRootXmlBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            if (prefix.WrittenCount > 0)
                await prefix.WriteToAsync(rootStream, cancellationToken).ConfigureAwait(false);

            var bodyStream = new Soap12BodyWriteStream(rootStream, soapOptions.StripBodyXmlDeclaration);
            _activeRootStream = bodyStream;
            _rootStarted = true;
            return bodyStream;
        }
        catch
        {
            await rootStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Writes the complete SOAP 1.2 wrapped root XOP XML Infoset part synchronously from an in-memory body XML buffer.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <param name="bodyInnerXmlUtf8">UTF-8 inner XML bytes to place inside <c>&lt;s:Body&gt;</c>.</param>
    public void WriteSoap12EnvelopePart(
        XmlMtomSoap12EnvelopeOptions soapOptions,
        ReadOnlyMemory<byte> bodyInnerXmlUtf8)
    {
        Stream bodyStream = OpenSoap12BodyStream(soapOptions);
        bool succeeded = false;
        try
        {
            if (!bodyInnerXmlUtf8.IsEmpty)
                bodyStream.Write(bodyInnerXmlUtf8.Span);
            succeeded = true;
        }
        finally
        {
            if (!succeeded && bodyStream is Soap12BodyWriteStream soapBody)
                soapBody.Abort();
            bodyStream.Dispose();
        }
    }

    /// <summary>
    /// Writes the complete SOAP 1.2 wrapped root XOP XML Infoset part asynchronously from an in-memory body XML buffer.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <param name="bodyInnerXmlUtf8">UTF-8 inner XML bytes to place inside <c>&lt;s:Body&gt;</c>.</param>
    /// <param name="cancellationToken">Cancellation token for the asynchronous write.</param>
    public async ValueTask WriteSoap12EnvelopePartAsync(
        XmlMtomSoap12EnvelopeOptions soapOptions,
        ReadOnlyMemory<byte> bodyInnerXmlUtf8,
        CancellationToken cancellationToken = default)
    {
        Stream bodyStream = await OpenSoap12BodyStreamAsync(soapOptions, cancellationToken).ConfigureAwait(false);
        bool succeeded = false;
        try
        {
            if (!bodyInnerXmlUtf8.IsEmpty)
                await bodyStream.WriteAsync(bodyInnerXmlUtf8, cancellationToken).ConfigureAwait(false);
            succeeded = true;
        }
        finally
        {
            if (!succeeded && bodyStream is Soap12BodyWriteStream soapBody)
                soapBody.Abort();
            await bodyStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Streams the complete SOAP 1.2 wrapped root XOP XML Infoset part synchronously from <paramref name="bodyInnerXml"/>,
    /// returning the total source bytes read from <paramref name="bodyInnerXml"/>.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <param name="bodyInnerXml">Readable stream supplying UTF-8 inner XML bytes for <c>&lt;s:Body&gt;</c>.</param>
    /// <returns>The total number of source bytes read from <paramref name="bodyInnerXml"/>.</returns>
    public long WriteSoap12EnvelopePart(
        XmlMtomSoap12EnvelopeOptions soapOptions,
        Stream bodyInnerXml)
    {
        ArgumentNullException.ThrowIfNull(bodyInnerXml);
        if (!bodyInnerXml.CanRead)
            throw new ArgumentException("SOAP 1.2 body stream must be readable.", nameof(bodyInnerXml));

        Stream bodyStream = OpenSoap12BodyStream(soapOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long totalRead = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = bodyInnerXml.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += read;
                bodyStream.Write(buffer.AsSpan(0, read));
            }
            succeeded = true;
            return totalRead;
        }
        finally
        {
            try
            {
                XmlZeroingArrayPool.Return(buffer);
            }
            finally
            {
                if (!succeeded && bodyStream is Soap12BodyWriteStream soapBody)
                    soapBody.Abort();
                bodyStream.Dispose();
            }
        }
    }

    /// <summary>
    /// Streams the complete SOAP 1.2 wrapped root XOP XML Infoset part asynchronously from <paramref name="bodyInnerXml"/>,
    /// returning the total source bytes read from <paramref name="bodyInnerXml"/>.
    /// </summary>
    /// <param name="soapOptions">SOAP 1.2 envelope and WS-Addressing header options.</param>
    /// <param name="bodyInnerXml">Readable stream supplying UTF-8 inner XML bytes for <c>&lt;s:Body&gt;</c>.</param>
    /// <param name="cancellationToken">Cancellation token for the asynchronous read and write.</param>
    /// <returns>The total number of source bytes read from <paramref name="bodyInnerXml"/>.</returns>
    public async ValueTask<long> WriteSoap12EnvelopePartAsync(
        XmlMtomSoap12EnvelopeOptions soapOptions,
        Stream bodyInnerXml,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bodyInnerXml);
        if (!bodyInnerXml.CanRead)
            throw new ArgumentException("SOAP 1.2 body stream must be readable.", nameof(bodyInnerXml));
        cancellationToken.ThrowIfCancellationRequested();

        Stream bodyStream = await OpenSoap12BodyStreamAsync(soapOptions, cancellationToken).ConfigureAwait(false);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long totalRead = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = await bodyInnerXml.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                totalRead += read;
                await bodyStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            succeeded = true;
            return totalRead;
        }
        finally
        {
            try
            {
                XmlZeroingArrayPool.Return(buffer);
            }
            finally
            {
                if (!succeeded && bodyStream is Soap12BodyWriteStream soapBody)
                    soapBody.Abort();
                await bodyStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public override string RegisterAttachment(ReadOnlyMemory<byte> data, string? contentType = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            throw new InvalidOperationException("Cannot register MTOM attachments after Complete has been called.");

        string safeCt = ValidateContentType(contentType);
        if (_attachments.Count + 1 >= _limits.MaxParts)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment count exceeds MaxParts limit ({_limits.MaxParts})."));
        if (data.Length > _limits.MaxPartBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
        if (_totalDeclaredBytes + data.Length > _limits.MaxTotalAttachmentBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));

        string cid = XmlXopCid.GenerateContentId(++_sequence);
        _attachments.Add(new QueuedAttachment(cid, safeCt, data, stream: null));
        _totalDeclaredBytes += data.Length;
        return cid;
    }

    /// <inheritdoc />
    public override string RegisterAttachment(Stream data, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            throw new InvalidOperationException("Cannot register MTOM attachments after Complete has been called.");
        if (!data.CanRead)
            throw new ArgumentException("Attachment stream must be readable.", nameof(data));

        string safeCt = ValidateContentType(contentType);
        if (_attachments.Count + 1 >= _limits.MaxParts)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment count exceeds MaxParts limit ({_limits.MaxParts})."));

        string cid = XmlXopCid.GenerateContentId(++_sequence);
        _attachments.Add(new QueuedAttachment(cid, safeCt, default, data));
        return cid;
    }

    /// <inheritdoc />
    public override bool TryOpenAttachment(string contentId, [NotNullWhen(true)] out Stream? stream)
    {
        stream = null;
        return false;
    }

    /// <summary>Writes all queued binary attachment MIME parts and the terminating MIME boundary synchronously.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (!_rootStarted)
            throw new InvalidOperationException("OpenRootXmlStream must be called before completing the MTOM package.");
        _completed = true;

        Stream? rootStream = _activeRootStream;
        _activeRootStream = null;
        rootStream?.Dispose();

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                QueuedAttachment att = _attachments[i];
                if (att.Stream is not null)
                {
                    bool useBase64;
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = StreamContainsBoundaryDelimiter(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal);
                    }

                    if (useBase64)
                    {
                        long remainingTotal = _limits.MaxTotalAttachmentBytes - streamedTotal;
                        if (remainingTotal < 0)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        long maxForPart = Math.Min(_limits.MaxPartBytes, remainingTotal);
                        streamedTotal += _multipart.WritePart(
                            att.Stream,
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Base64,
                            additionalHeaders: null,
                            maxBytes: maxForPart);
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        using Stream partOut = _multipart.OpenPartStream(
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Binary,
                            additionalHeaders: null,
                            maxBytes: _limits.MaxPartBytes);
                        long partBytes = 0;
                        int carry = 0;
                        int read;
                        while ((read = att.Stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            partBytes += read;
                            streamedTotal += read;
                            if (partBytes > _limits.MaxPartBytes)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                            if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                            if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                                throw new XmlProcessingException("MTOM binary attachment payload contains the active MIME boundary delimiter.");
                            partOut.Write(buffer, 0, read);
                        }
                    }
                }
                else
                {
                    bool useBase64 = !att.Memory.IsEmpty && _multipart.ContainsBoundaryDelimiter(att.Memory.Span);
                    _multipart.WritePart(
                        att.Memory.Span,
                        att.ContentType,
                        att.ContentId,
                        useBase64 ? XmlMultipartTransferEncoding.Base64 : XmlMultipartTransferEncoding.Binary);
                }
            }

            _multipart.Complete();
        }
        finally
        {
            try
            {
                if (tailBuf is not null) XmlZeroingArrayPool.Return(tailBuf);
            }
            finally
            {
                if (buffer is not null) XmlZeroingArrayPool.Return(buffer);
            }
        }
    }

    /// <summary>Writes all queued binary attachment MIME parts and the terminating MIME boundary asynchronously.</summary>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (!_rootStarted)
            throw new InvalidOperationException("OpenRootXmlStream must be called before completing the MTOM package.");
        _completed = true;

        Stream? rootStream = _activeRootStream;
        _activeRootStream = null;
        if (rootStream is not null)
            await rootStream.DisposeAsync().ConfigureAwait(false);

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QueuedAttachment att = _attachments[i];
                if (att.Stream is not null)
                {
                    bool useBase64;
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = await StreamContainsBoundaryDelimiterAsync(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal, cancellationToken).ConfigureAwait(false);
                    }

                    if (useBase64)
                    {
                        long remainingTotal = _limits.MaxTotalAttachmentBytes - streamedTotal;
                        if (remainingTotal < 0)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        long maxForPart = Math.Min(_limits.MaxPartBytes, remainingTotal);
                        streamedTotal += await _multipart.WritePartAsync(
                            att.Stream,
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Base64,
                            additionalHeaders: null,
                            maxBytes: maxForPart,
                            cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        Stream partOut = await _multipart.OpenPartStreamAsync(
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Binary,
                            additionalHeaders: null,
                            maxBytes: _limits.MaxPartBytes,
                            cancellationToken).ConfigureAwait(false);
                        await using (partOut.ConfigureAwait(false))
                        {
                            long partBytes = 0;
                            int carry = 0;
                            int read;
                            while ((read = await att.Stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                partBytes += read;
                                streamedTotal += read;
                                if (partBytes > _limits.MaxPartBytes)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                                if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                                    throw new XmlProcessingException("MTOM binary attachment payload contains the active MIME boundary delimiter.");
                                await partOut.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            }
                        }
                    }
                }
                else
                {
                    bool useBase64 = !att.Memory.IsEmpty && _multipart.ContainsBoundaryDelimiter(att.Memory.Span);
                    await _multipart.WritePartAsync(
                        att.Memory,
                        att.ContentType,
                        att.ContentId,
                        useBase64 ? XmlMultipartTransferEncoding.Base64 : XmlMultipartTransferEncoding.Binary,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            await _multipart.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (tailBuf is not null) XmlZeroingArrayPool.Return(tailBuf);
            }
            finally
            {
                if (buffer is not null) XmlZeroingArrayPool.Return(buffer);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stream? active = _activeRootStream;
        _activeRootStream = null;
        if (active is Soap12BodyWriteStream soapBody)
            soapBody.Abort();
        _multipart.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        Stream? active = _activeRootStream;
        _activeRootStream = null;
        if (active is Soap12BodyWriteStream soapBody)
            soapBody.Abort();
        return _multipart.DisposeAsync();
    }

    private XmlPooledBufferWriter BuildSoap12EnvelopePrefix(XmlMtomSoap12EnvelopeOptions soapOptions)
    {
        if (!string.IsNullOrWhiteSpace(soapOptions.Action))
            XmlMtomSoap12EnvelopeOptions.ValidateAction(soapOptions.Action);

        bool hasWsa = soapOptions.HasWsaHeaders;
        bool hasCustomWsa = false;
        if (soapOptions.EnvelopeNamespaces is not null)
        {
            foreach (KeyValuePair<string, string> kv in soapOptions.EnvelopeNamespaces)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || string.Equals(kv.Key, "xmlns", StringComparison.Ordinal))
                    throw new ArgumentException("SOAP 1.2 envelope namespace prefix cannot be empty or 'xmlns'.", nameof(soapOptions));
                if (string.IsNullOrWhiteSpace(kv.Value))
                    throw new ArgumentException("SOAP 1.2 envelope namespace URI cannot be empty.", nameof(soapOptions));
                if (string.Equals(kv.Key, "s", StringComparison.Ordinal) &&
                    !string.Equals(kv.Value, Soap12EnvelopeNamespace, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"SOAP 1.2 envelope prefix 's' must map to '{Soap12EnvelopeNamespace}'.", nameof(soapOptions));
                }
                if (string.Equals(kv.Key, "wsa", StringComparison.Ordinal))
                {
                    if (hasWsa && !string.Equals(kv.Value, WsaNamespace, StringComparison.Ordinal))
                        throw new ArgumentException($"SOAP 1.2 envelope prefix 'wsa' must map to '{WsaNamespace}' when WS-Addressing headers are set.", nameof(soapOptions));
                    hasCustomWsa = true;
                }
            }
        }

        ReadOnlySpan<byte> additionalHeader = ReadOnlySpan<byte>.Empty;
        if (!soapOptions.AdditionalHeaderXmlUtf8.IsEmpty)
            additionalHeader = XmlWhitespace.Trim(XmlEncoding.TrimLeadingBomAndXmlDeclaration(soapOptions.AdditionalHeaderXmlUtf8.Span));

        var buffer = new XmlPooledBufferWriter(initialCapacity: 256, zeroBuffersOnDispose: true, maxBytes: _limits.MaxRootXmlBytes);
        try
        {
            using var writer = new Utf8XmlWriter(
                buffer,
                new XmlWriterOptions
                {
                    MaxDepth = 64,
                    MaxDocumentBytes = _limits.MaxRootXmlBytes,
                    NamespaceMode = true,
                    LexicalMode = true,
                });

            if (soapOptions.EmitXmlDeclaration)
                writer.XmlDeclaration(includeEncoding: true, standalone: null);

            writer.StartElement("s:Envelope");
            writer.Attribute("xmlns:s", Soap12EnvelopeNamespace);

            if (hasWsa && !hasCustomWsa)
                writer.Attribute("xmlns:wsa", WsaNamespace);

            if (soapOptions.EnvelopeNamespaces is not null)
            {
                foreach (KeyValuePair<string, string> kv in soapOptions.EnvelopeNamespaces)
                {
                    if (string.Equals(kv.Key, "s", StringComparison.Ordinal))
                        continue;
                    writer.Attribute("xmlns:" + kv.Key, kv.Value);
                }
            }

            if (hasWsa || !additionalHeader.IsEmpty)
            {
                writer.StartElement("s:Header");
                if (!string.IsNullOrWhiteSpace(soapOptions.Action))
                {
                    writer.StartElement("wsa:Action");
                    writer.Text(soapOptions.Action);
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(soapOptions.To))
                {
                    writer.StartElement("wsa:To");
                    writer.Text(soapOptions.To);
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(soapOptions.From))
                {
                    writer.StartElement("wsa:From");
                    writer.StartElement("wsa:Address");
                    writer.Text(soapOptions.From);
                    writer.EndElement();
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(soapOptions.MessageId))
                {
                    writer.StartElement("wsa:MessageID");
                    writer.Text(soapOptions.MessageId);
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(soapOptions.RelatesTo))
                {
                    writer.StartElement("wsa:RelatesTo");
                    writer.Text(soapOptions.RelatesTo);
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(soapOptions.ReplyTo))
                {
                    writer.StartElement("wsa:ReplyTo");
                    writer.StartElement("wsa:Address");
                    writer.Text(soapOptions.ReplyTo);
                    writer.EndElement();
                    writer.EndElement();
                }
                if (!additionalHeader.IsEmpty)
                    writer.WriteRawUtf8(additionalHeader);
                writer.EndElement();
            }

            writer.StartElement("s:Body");
            writer.WriteRawUtf8(ReadOnlySpan<byte>.Empty);
            writer.Flush();
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private bool CheckChunkForDelimiter(ReadOnlySpan<byte> chunk, byte[] tailBuf, ref int carry)
    {
        int overlap = _multipart.BoundaryDelimiterBytes.Length - 1;
        if (overlap > 0 && carry > 0)
        {
            int take = Math.Min(overlap, chunk.Length);
            chunk[..take].CopyTo(tailBuf.AsSpan(carry));
            if (tailBuf.AsSpan(0, carry + take).IndexOf(_multipart.BoundaryDelimiterBytes) >= 0)
                return true;
        }

        if (chunk.IndexOf(_multipart.BoundaryDelimiterBytes) >= 0)
            return true;

        if (overlap > 0)
        {
            if (chunk.Length >= overlap)
            {
                chunk[^overlap..].CopyTo(tailBuf);
                carry = overlap;
            }
            else
            {
                int total = carry + chunk.Length;
                if (total > overlap)
                {
                    int drop = total - overlap;
                    tailBuf.AsSpan(drop, carry - drop).CopyTo(tailBuf);
                    carry -= drop;
                }
                chunk.CopyTo(tailBuf.AsSpan(carry));
                carry += chunk.Length;
            }
        }
        return false;
    }

    private bool StreamContainsBoundaryDelimiter(
        Stream stream,
        byte[] buffer,
        byte[] tailBuf,
        long maxPartBytes,
        long maxTotalBytes,
        long streamedTotal)
    {
        long startPos = stream.Position;
        long partBytes = 0;
        int carry = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                partBytes += read;
                streamedTotal += read;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                {
                    succeeded = true;
                    return true;
                }
            }
            succeeded = true;
            return false;
        }
        finally
        {
            if (succeeded)
                stream.Position = startPos;
            else
            {
                try { stream.Position = startPos; }
                catch { /* Do not mask the primary read/quota/cancellation failure. */ }
            }
        }
    }

    private async ValueTask<bool> StreamContainsBoundaryDelimiterAsync(
        Stream stream,
        byte[] buffer,
        byte[] tailBuf,
        long maxPartBytes,
        long maxTotalBytes,
        long streamedTotal,
        CancellationToken cancellationToken)
    {
        long startPos = stream.Position;
        long partBytes = 0;
        int carry = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                partBytes += read;
                streamedTotal += read;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                {
                    succeeded = true;
                    return true;
                }
            }
            succeeded = true;
            return false;
        }
        finally
        {
            if (succeeded)
                stream.Position = startPos;
            else
            {
                try { stream.Position = startPos; }
                catch { /* Do not mask the primary read/quota/cancellation failure. */ }
            }
        }
    }

    private static string ValidateBoundary(string value)
    {
        if (!XmlMultipartContentType.IsValidBoundary(value))
            throw new ArgumentException("MIME boundary length must be between 1 and 70 valid RFC 2046 characters.", nameof(value));
        return value;
    }

    private static string ValidateContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return "application/octet-stream";
        if (contentType.AsSpan().ContainsAny('\r', '\n', '\0'))
            throw new ArgumentException("MIME header value contains forbidden CR, LF, or NUL character.", nameof(contentType));
        return ValidateMimeToken(contentType.Trim(), nameof(contentType));
    }

    private static string ValidateMimeToken(string value, string paramName)
    {
        if (value.Length == 0 || value.Length > 512)
            throw new ArgumentException("Invalid MIME header value length.", paramName);
        if (value.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E'))
            throw new ArgumentException("MIME header value contains forbidden control or non-ASCII character.", paramName);
        return value;
    }

    private sealed class Soap12BodyWriteStream(Stream inner, bool stripBodyXmlDeclaration) : Stream
    {
        private const int MaxXmlDeclBytes = 512;
        private static ReadOnlySpan<byte> XmlDeclPrefix => "<?xml"u8;

        private enum PrefixState
        {
            Start = 0,
            AfterBom = 1,
            InXmlDecl = 2,
            TrimLeadingWhitespace = 3,
            PassThrough = 4,
        }

        [InlineArray(8)]
        private struct PrefixBuffer8
        {
            private byte _element0;
        }

        private PrefixState _state = stripBodyXmlDeclaration ? PrefixState.Start : PrefixState.PassThrough;
        private PrefixBuffer8 _prefixBuf;
        private int _prefixLen;
        private int _declBytesSeen;
        private bool _declPrevQuestion;
        private long _written;
        private bool _aborted;
        private bool _disposed;

        internal void Abort()
        {
            _aborted = true;
            CryptographicOperations.ZeroMemory(_prefixBuf);
            _prefixLen = 0;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed && !_aborted && inner.CanWrite;
        public override long Length => _written;
        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_aborted && inner.CanWrite)
                inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return !_aborted && inner.CanWrite ? inner.FlushAsync(cancellationToken) : Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            if (buffer.IsEmpty)
                return;

            if (_state == PrefixState.PassThrough)
            {
                try
                {
                    inner.Write(buffer);
                    _written += buffer.Length;
                    return;
                }
                catch
                {
                    Abort();
                    throw;
                }
            }

            try
            {
                ProcessPrefix(buffer, out int flushPrefixLen, out int forwardOffset);
                if (flushPrefixLen > 0)
                {
                    ReadOnlySpan<byte> prefixSpan = ((ReadOnlySpan<byte>)_prefixBuf)[..flushPrefixLen];
                    inner.Write(prefixSpan);
                    _written += flushPrefixLen;
                    CryptographicOperations.ZeroMemory(_prefixBuf);
                    _prefixLen = 0;
                }

                if (forwardOffset < buffer.Length)
                {
                    ReadOnlySpan<byte> tail = buffer[forwardOffset..];
                    inner.Write(tail);
                    _written += tail.Length;
                }
            }
            catch
            {
                Abort();
                throw;
            }
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            Write(new ReadOnlySpan<byte>(ref value));
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return ValueTask.CompletedTask;

            if (_state == PrefixState.PassThrough)
                return WriteInnerAsync(buffer, cancellationToken);

            int flushPrefixLen;
            int forwardOffset;
            try
            {
                ProcessPrefix(buffer.Span, out flushPrefixLen, out forwardOffset);
            }
            catch
            {
                Abort();
                throw;
            }

            if (flushPrefixLen == 0)
            {
                if (forwardOffset >= buffer.Length)
                    return ValueTask.CompletedTask;
                return WriteInnerAsync(buffer[forwardOffset..], cancellationToken);
            }

            return FlushPrefixAndWriteTailAsync(buffer, flushPrefixLen, forwardOffset, cancellationToken);
        }

        private async ValueTask WriteInnerAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            try
            {
                await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                _written += buffer.Length;
            }
            catch
            {
                Abort();
                throw;
            }
        }

        private async ValueTask FlushPrefixAndWriteTailAsync(
            ReadOnlyMemory<byte> buffer,
            int flushPrefixLen,
            int forwardOffset,
            CancellationToken cancellationToken)
        {
            byte[] flushBuf = ArrayPool<byte>.Shared.Rent(flushPrefixLen);
            try
            {
                ((ReadOnlySpan<byte>)_prefixBuf)[..flushPrefixLen].CopyTo(flushBuf);
                CryptographicOperations.ZeroMemory(_prefixBuf);
                _prefixLen = 0;
                await inner.WriteAsync(flushBuf.AsMemory(0, flushPrefixLen), cancellationToken).ConfigureAwait(false);
                _written += flushPrefixLen;
            }
            catch
            {
                Abort();
                throw;
            }
            finally
            {
                XmlZeroingArrayPool.Return(flushBuf);
            }

            if (forwardOffset < buffer.Length)
            {
                await WriteInnerAsync(buffer[forwardOffset..], cancellationToken).ConfigureAwait(false);
            }
        }

        private void ProcessPrefix(ReadOnlySpan<byte> input, out int flushPrefixLen, out int forwardOffset)
        {
            flushPrefixLen = 0;
            int pos = 0;

            while (pos < input.Length && _state != PrefixState.PassThrough)
            {
                byte b = input[pos];
                switch (_state)
                {
                    case PrefixState.Start:
                        if ((_prefixLen == 0 && b == 0xEF) ||
                            (_prefixLen == 1 && b == 0xBB))
                        {
                            _prefixBuf[_prefixLen++] = b;
                            pos++;
                        }
                        else if (_prefixLen == 2 && b == 0xBF)
                        {
                            CryptographicOperations.ZeroMemory(_prefixBuf);
                            _prefixLen = 0;
                            pos++;
                            _state = PrefixState.AfterBom;
                        }
                        else if (_prefixLen > 0)
                        {
                            flushPrefixLen = _prefixLen;
                            _state = PrefixState.PassThrough;
                        }
                        else
                        {
                            _state = PrefixState.AfterBom;
                        }
                        break;

                    case PrefixState.AfterBom:
                        if (_prefixLen < XmlDeclPrefix.Length)
                        {
                            if (b == XmlDeclPrefix[_prefixLen])
                            {
                                _prefixBuf[_prefixLen++] = b;
                                pos++;
                            }
                            else
                            {
                                flushPrefixLen = _prefixLen;
                                _state = PrefixState.PassThrough;
                            }
                        }
                        else
                        {
                            if (XmlWhitespace.IsXmlWhitespace(b))
                            {
                                CryptographicOperations.ZeroMemory(_prefixBuf);
                                _prefixLen = 0;
                                _declBytesSeen = 6;
                                _declPrevQuestion = false;
                                pos++;
                                _state = PrefixState.InXmlDecl;
                            }
                            else
                            {
                                flushPrefixLen = _prefixLen;
                                _state = PrefixState.PassThrough;
                            }
                        }
                        break;

                    case PrefixState.InXmlDecl:
                        _declBytesSeen++;
                        if (_declBytesSeen > MaxXmlDeclBytes)
                        {
                            Abort();
                            throw new XmlProcessingException("SOAP 1.2 body XML declaration exceeds maximum supported length (512 bytes).");
                        }
                        pos++;
                        if (_declPrevQuestion && b == (byte)'>')
                        {
                            _declPrevQuestion = false;
                            _state = PrefixState.TrimLeadingWhitespace;
                        }
                        else
                        {
                            _declPrevQuestion = b == (byte)'?';
                        }
                        break;

                    case PrefixState.TrimLeadingWhitespace:
                        if (XmlWhitespace.IsXmlWhitespace(b))
                        {
                            pos++;
                        }
                        else
                        {
                            _state = PrefixState.PassThrough;
                        }
                        break;
                }
            }

            forwardOffset = pos;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                try
                {
                    if (!_aborted && inner.CanWrite)
                    {
                        if (_state == PrefixState.InXmlDecl)
                            throw new XmlProcessingException("Unterminated XML declaration in SOAP 1.2 body.");

                        if (_prefixLen > 0)
                        {
                            inner.Write(((ReadOnlySpan<byte>)_prefixBuf)[.._prefixLen]);
                            _written += _prefixLen;
                        }

                        inner.Write(s_soap12Suffix);
                        _written += s_soap12Suffix.Length;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(_prefixBuf);
                    _prefixLen = 0;
                    inner.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                try
                {
                    if (!_aborted && inner.CanWrite)
                    {
                        if (_state == PrefixState.InXmlDecl)
                            throw new XmlProcessingException("Unterminated XML declaration in SOAP 1.2 body.");

                        if (_prefixLen > 0)
                        {
                            int len = _prefixLen;
                            byte[] flushBuf = ArrayPool<byte>.Shared.Rent(len);
                            try
                            {
                                ((ReadOnlySpan<byte>)_prefixBuf)[..len].CopyTo(flushBuf);
                                CryptographicOperations.ZeroMemory(_prefixBuf);
                                _prefixLen = 0;
                                await inner.WriteAsync(flushBuf.AsMemory(0, len)).ConfigureAwait(false);
                                _written += len;
                            }
                            finally
                            {
                                XmlZeroingArrayPool.Return(flushBuf);
                            }
                        }

                        await inner.WriteAsync(s_soap12Suffix.AsMemory()).ConfigureAwait(false);
                        _written += s_soap12Suffix.Length;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(_prefixBuf);
                    _prefixLen = 0;
                    await inner.DisposeAsync().ConfigureAwait(false);
                }
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
