// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using CoreXml.Mtom;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;

namespace CoreXml.CoreWCF
{
    /// <summary>
    /// Streaming MTOM/XOP <see cref="MessageEncodingBindingElement"/> backed by <see cref="XmlMtomPackageWriter"/>
    /// and <see cref="XmlMtomPackageReader"/>. Externalizes binary and <see cref="Stream"/> payloads above
    /// <see cref="MtomThresholdBytes"/> into MIME <c>multipart/related</c> attachments without buffering
    /// multi-megabyte attachments in managed memory.
    /// </summary>
    public sealed class CoreXmlMtomMessageEncodingBindingElement : MessageEncodingBindingElement
    {
        private MessageVersion _messageVersion;
        private Encoding _writeEncoding;
        private int _mtomThresholdBytes = XmlXopLimits.DefaultMtomThresholdBytes;
        private XmlXopLimits _limits = new();
        private readonly XmlDictionaryReaderQuotas _readerQuotas = new();

        /// <summary>Initializes a new <see cref="CoreXmlMtomMessageEncodingBindingElement"/> using SOAP 1.2 WS-Addressing 1.0 and UTF-8.</summary>
        public CoreXmlMtomMessageEncodingBindingElement()
            : this(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
        {
        }

        /// <summary>Initializes a new <see cref="CoreXmlMtomMessageEncodingBindingElement"/> with the specified SOAP version and encoding.</summary>
        public CoreXmlMtomMessageEncodingBindingElement(MessageVersion messageVersion, Encoding writeEncoding)
        {
            _messageVersion = messageVersion ?? throw new ArgumentNullException(nameof(messageVersion));
            _writeEncoding = writeEncoding ?? throw new ArgumentNullException(nameof(writeEncoding));
        }

        private CoreXmlMtomMessageEncodingBindingElement(CoreXmlMtomMessageEncodingBindingElement other)
        {
            _messageVersion = other._messageVersion;
            _writeEncoding = other._writeEncoding;
            _mtomThresholdBytes = other._mtomThresholdBytes;
            _limits = other._limits.Clone();
            other._readerQuotas.CopyTo(_readerQuotas);
        }

        /// <inheritdoc />
        public override MessageVersion MessageVersion
        {
            get => _messageVersion;
            set => _messageVersion = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Gets or sets the character encoding for the root XOP XML Infoset part (defaults to UTF-8).</summary>
        public Encoding WriteEncoding
        {
            get => _writeEncoding;
            set => _writeEncoding = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Gets or sets the minimum binary payload size in bytes before externalizing as <c>&lt;xop:Include&gt;</c>. Defaults to 768 bytes.</summary>
        public int MtomThresholdBytes
        {
            get => _mtomThresholdBytes;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _mtomThresholdBytes = value;
            }
        }

        /// <summary>Gets or sets the MTOM/XOP resource and spill limits.</summary>
        public XmlXopLimits Limits
        {
            get => _limits;
            set => _limits = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Gets the XML reader quotas applied to the root XOP XML Infoset reader.</summary>
        public XmlDictionaryReaderQuotas ReaderQuotas => _readerQuotas;

        /// <inheritdoc />
        public override MessageEncoderFactory CreateMessageEncoderFactory()
        {
            var quotasCopy = new XmlDictionaryReaderQuotas();
            _readerQuotas.CopyTo(quotasCopy);
            return new CoreXmlMtomMessageEncoderFactory(_messageVersion, _writeEncoding, _mtomThresholdBytes, _limits.Clone(), quotasCopy);
        }

        /// <inheritdoc />
        public override BindingElement Clone() => new CoreXmlMtomMessageEncodingBindingElement(this);

        /// <inheritdoc />
#pragma warning disable RS0041 // CoreWCF.Channels.BindingElement.GetProperty<T> is compiled without nullable annotations.
        public override T? GetProperty<T>(BindingContext context) where T : class
#pragma warning restore RS0041
        {
            ArgumentNullException.ThrowIfNull(context);
            if (typeof(T) == typeof(XmlDictionaryReaderQuotas))
                return (T)(object)_readerQuotas;
            return base.GetProperty<T>(context);
        }
    }

    internal sealed class CoreXmlMtomMessageEncoderFactory : MessageEncoderFactory
    {
        private readonly MessageVersion _messageVersion;
        private readonly CoreXmlMtomMessageEncoder _encoder;

        public CoreXmlMtomMessageEncoderFactory(
            MessageVersion messageVersion,
            Encoding writeEncoding,
            int thresholdBytes,
            XmlXopLimits limits,
            XmlDictionaryReaderQuotas readerQuotas)
        {
            _messageVersion = messageVersion;
            _encoder = new CoreXmlMtomMessageEncoder(messageVersion, writeEncoding, thresholdBytes, limits, readerQuotas);
        }

        public override MessageEncoder Encoder => _encoder;
        public override MessageVersion MessageVersion => _messageVersion;
    }

    internal sealed class CoreXmlMtomMessageEncoder : MessageEncoder
    {
        private readonly MessageVersion _messageVersion;
        private readonly Encoding _writeEncoding;
        private readonly int _thresholdBytes;
        private readonly XmlXopLimits _limits;
        private readonly XmlDictionaryReaderQuotas _readerQuotas;
        private readonly string _startInfo;
        private readonly string _startContentId;
        private readonly AsyncLocal<PendingBoundary?> _pendingBoundary = new();

        private sealed class PendingBoundary(string value, bool fromWrite)
        {
            private int _consumed;
            public string Value { get; } = value;
            public bool FromWrite { get; } = fromWrite;
            public bool IsConsumed => Volatile.Read(ref _consumed) != 0;
            public bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
        }

        public CoreXmlMtomMessageEncoder(
            MessageVersion messageVersion,
            Encoding writeEncoding,
            int thresholdBytes,
            XmlXopLimits limits,
            XmlDictionaryReaderQuotas readerQuotas)
        {
            _messageVersion = messageVersion;
            _writeEncoding = writeEncoding;
            _thresholdBytes = thresholdBytes;
            _limits = limits;
            _readerQuotas = readerQuotas;
            _startInfo = messageVersion.Envelope == EnvelopeVersion.Soap11 ? "text/xml" : "application/soap+xml";
            _startContentId = "http://tempuri.org/0";
        }

        public override string ContentType
        {
            get
            {
                PendingBoundary? pending = _pendingBoundary.Value;
                if (pending is not null && !pending.IsConsumed)
                {
                    if (pending.FromWrite)
                    {
                        if (pending.TryConsume())
                        {
                            _pendingBoundary.Value = null;
                            return FormatContentType(pending.Value);
                        }
                    }
                    else
                    {
                        return FormatContentType(pending.Value);
                    }
                }

                string boundary = CreateCsprngBoundary();
                _pendingBoundary.Value = new PendingBoundary(boundary, fromWrite: false);
                return FormatContentType(boundary);
            }
        }

        private string FormatContentType(string boundary) =>
            $"multipart/related; type=\"application/xop+xml\";start=\"<{_startContentId}>\";boundary=\"{boundary}\";start-info=\"{_startInfo}\"";

        private static string CreateCsprngBoundary()
        {
            StackBuffer32<byte> randomStorage = default;
            Span<byte> random = randomStorage.AsSpan(24);
            RandomNumberGenerator.Fill(random);
            return string.Concat("stx-mtom-", Convert.ToHexStringLower(random));
        }

        private string TakeBoundaryForWrite()
        {
            PendingBoundary? pending = _pendingBoundary.Value;
            if (pending is not null && !pending.FromWrite && pending.TryConsume())
            {
                _pendingBoundary.Value = null;
                return pending.Value;
            }

            string boundary = CreateCsprngBoundary();
            _pendingBoundary.Value = new PendingBoundary(boundary, fromWrite: true);
            return boundary;
        }

        private void ClearPendingBoundaryIfMatches(string boundary)
        {
            PendingBoundary? pending = _pendingBoundary.Value;
            if (pending is not null && string.Equals(pending.Value, boundary, StringComparison.Ordinal))
            {
                pending.TryConsume();
                _pendingBoundary.Value = null;
            }
        }
        public override string MediaType => XmlXopConstants.MultipartRelatedMediaType;
        public override MessageVersion MessageVersion => _messageVersion;

        public override bool IsContentTypeSupported(string contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType))
                return false;
            if (XmlMtomPackageReader.IsMtomContentType(contentType))
                return true;
            if (contentType.StartsWith(_startInfo, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        public override Message ReadMessage(ArraySegment<byte> buffer, BufferManager? bufferManager, string contentType)
        {
            ArgumentNullException.ThrowIfNull(buffer.Array, nameof(buffer));

            if (XmlMtomPackageReader.IsMtomContentType(contentType))
            {
                XmlMtomPackageReader package;
                try
                {
                    using var directStream = new MemoryStream(buffer.Array, buffer.Offset, buffer.Count, writable: false);
                    package = XmlMtomPackageReader.Read(directStream, contentType, _limits);
                }
                finally
                {
                    bufferManager?.ReturnBuffer(buffer.Array);
                }

                return CreateMtomMessage(package, int.MaxValue);
            }

            byte[] array = buffer.Array;
            OnXmlDictionaryReaderClose? onClose = bufferManager is null
                ? null
                : _ => bufferManager.ReturnBuffer(array);
            XmlDictionaryReader reader;
            try
            {
                reader = XmlDictionaryReader.CreateTextReader(
                    array,
                    buffer.Offset,
                    buffer.Count,
                    encoding: null,
                    _readerQuotas,
                    onClose);
            }
            catch
            {
                bufferManager?.ReturnBuffer(array);
                throw;
            }

            try
            {
                return Message.CreateMessage(reader, int.MaxValue, _messageVersion);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        public override async Task<Message> ReadMessageAsync(Stream stream, int maxSizeOfHeaders, string contentType)
        {
            ArgumentNullException.ThrowIfNull(stream);

            if (XmlMtomPackageReader.IsMtomContentType(contentType))
            {
                XmlMtomPackageReader package = await XmlMtomPackageReader.ReadAsync(stream, contentType, _limits).ConfigureAwait(false);
                return CreateMtomMessage(package, maxSizeOfHeaders);
            }

            int maxBytes = _limits.MaxRootXmlBytes;
            int initialCapacity = stream.CanSeek
                ? (int)Math.Min(Math.Max(stream.Length - stream.Position, 0), maxBytes)
                : 4096;
            var pooled = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes);
            IMemoryOwner<byte>? lease = null;
            bool ownershipTransferred = false;
            try
            {
                if (!await pooled.TryReadFromAsync(stream).ConfigureAwait(false))
                    throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"Message size exceeds MaxRootXmlBytes ({maxBytes})."));

                lease = pooled.LeaseWrittenMemory();
                if (!MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)lease.Memory, out ArraySegment<byte> segment) || segment.Array is null)
                    throw new InvalidOperationException("Pooled buffer is not array-backed.");

                IMemoryOwner<byte> ownedLease = lease;
                XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(
                    segment.Array,
                    segment.Offset,
                    segment.Count,
                    encoding: null,
                    _readerQuotas,
                    onClose: _ =>
                    {
                        try { ownedLease.Dispose(); }
                        finally { pooled.Dispose(); }
                    });
                ownershipTransferred = true;
                try
                {
                    return Message.CreateMessage(reader, maxSizeOfHeaders, _messageVersion);
                }
                catch
                {
                    reader.Dispose();
                    throw;
                }
            }
            catch
            {
                if (!ownershipTransferred)
                {
                    try { lease?.Dispose(); }
                    finally { pooled.Dispose(); }
                }
                throw;
            }
        }

        public override ArraySegment<byte> WriteMessage(Message message, int maxMessageSize, BufferManager bufferManager, int messageOffset)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(bufferManager);
            ArgumentOutOfRangeException.ThrowIfNegative(maxMessageSize);
            ArgumentOutOfRangeException.ThrowIfNegative(messageOffset);

            if (maxMessageSize == 0)
                throw new QuotaExceededException($"MTOM buffer size exceeds maxMessageSize (0).");

            using var buffer = new XmlPooledBufferWriter(
                Math.Min(Math.Max(maxMessageSize, 256), 16 * 1024),
                zeroBuffersOnDispose: true,
                maxBytes: maxMessageSize);
            using var bufferStream = new OverflowTrackingStream(buffer.AsWriteStream(leaveOpen: true));
            try
            {
                WriteMtomPackageSync(message, bufferStream);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && bufferStream.Overflowed)
            {
                throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"MTOM buffer size exceeds maxMessageSize ({maxMessageSize})."), ex);
            }

            ReadOnlySpan<byte> written = buffer.WrittenSpan;
            int totalSize = checked(written.Length + messageOffset);
            byte[] rented = bufferManager.TakeBuffer(totalSize);
            try
            {
                written.CopyTo(rented.AsSpan(messageOffset));
            }
            catch
            {
                bufferManager.ReturnBuffer(rented);
                throw;
            }
            return new ArraySegment<byte>(rented, messageOffset, written.Length);
        }

        public override Task WriteMessageAsync(Message message, Stream stream)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(stream);

            // Capture boundary synchronously before the async state machine copies ExecutionContext
            // so callers that read ContentType immediately after WriteMessageAsync observe the matching boundary.
            string boundary = TakeBoundaryForWrite();
            return WriteMessageCoreAsync(message, stream, boundary);
        }

        private async Task WriteMessageCoreAsync(Message message, Stream stream, string boundary)
        {
            CoreXmlMtomXmlDictionaryWriter? mtomWriter = null;
            try
            {
                var package = new XmlMtomPackageWriter(stream, _startInfo, boundary, _startContentId, _limits, leaveOpen: true);
                await using (package.ConfigureAwait(false))
                {
                    // Serialize the bounded SOAP XML Infoset (containing lightweight <xop:Include/> references)
                    // into a pooled buffer stream so XmlDictionaryWriter never triggers synchronous I/O on Kestrel's
                    // HttpResponseStream (where AllowSynchronousIO defaults to false), then stream root XML
                    // and all queued binary attachments asynchronously.
                    using var rootWriter = new XmlPooledBufferWriter(
                        Math.Min(Math.Max(_limits.MaxRootXmlBytes, 256), 16 * 1024),
                        zeroBuffersOnDispose: true,
                        maxBytes: _limits.MaxRootXmlBytes);
                    using var rootBuffer = new OverflowTrackingStream(rootWriter.AsWriteStream(leaveOpen: true));
                    try
                    {
                        using (XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootBuffer, _writeEncoding, ownsStream: false))
                        using (mtomWriter = new CoreXmlMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes, returnRentedOnDispose: false))
                        {
                            try
                            {
                                message.WriteMessage(mtomWriter);
                                mtomWriter.Flush();
                            }
                            catch
                            {
                                rootBuffer.Abort();
                                throw;
                            }
                        }
                    }
                    catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && rootBuffer.Overflowed)
                    {
                        throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"MTOM buffer size exceeds MaxRootXmlBytes ({_limits.MaxRootXmlBytes})."), ex);
                    }

                    Stream rootStream = await package.OpenRootXmlStreamAsync().ConfigureAwait(false);
                    await using (rootStream.ConfigureAwait(false))
                    {
                        await rootWriter.WriteToAsync(rootStream).ConfigureAwait(false);
                    }
                    await package.CompleteAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                ClearPendingBoundaryIfMatches(boundary);
                throw;
            }
            finally
            {
                mtomWriter?.ReturnRentedBuffers();
            }
        }

        private void WriteMtomPackageSync(Message message, Stream stream)
        {
            string boundary = TakeBoundaryForWrite();
            CoreXmlMtomXmlDictionaryWriter? mtomWriter = null;
            try
            {
                using var package = new XmlMtomPackageWriter(stream, _startInfo, boundary, _startContentId, _limits, leaveOpen: true);
                using (Stream rootStream = package.OpenRootXmlStream())
                {
                    using XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootStream, _writeEncoding, ownsStream: false);
                    using (mtomWriter = new CoreXmlMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes, returnRentedOnDispose: false))
                    {
                        try
                        {
                            message.WriteMessage(mtomWriter);
                            mtomWriter.Flush();
                        }
                        catch
                        {
                            if (stream is OverflowTrackingStream ots)
                                ots.Abort();
                            throw;
                        }
                    }
                }
                package.Complete();
            }
            catch
            {
                ClearPendingBoundaryIfMatches(boundary);
                throw;
            }
            finally
            {
                mtomWriter?.ReturnRentedBuffers();
            }
        }

        private Message CreateMtomMessage(XmlMtomPackageReader package, int maxSizeOfHeaders)
        {
            Stream? rootStream = null;
            XmlDictionaryReader? innerReader = null;
            CoreXmlMtomXmlDictionaryReader? mtomReader = null;
            try
            {
                rootStream = package.CreateRootXmlStream();
                innerReader = XmlDictionaryReader.CreateTextReader(rootStream, _readerQuotas);
                mtomReader = new CoreXmlMtomXmlDictionaryReader(innerReader, package, rootStream);
                return Message.CreateMessage(mtomReader, maxSizeOfHeaders, _messageVersion);
            }
            catch
            {
                if (mtomReader is not null)
                {
                    mtomReader.Dispose();
                }
                else
                {
                    try
                    {
                        try { innerReader?.Dispose(); }
                        finally { rootStream?.Dispose(); }
                    }
                    finally
                    {
                        package.Dispose();
                    }
                }
                throw;
            }
        }

        private sealed class OverflowTrackingStream(Stream inner) : Stream
        {
            private bool _aborted;
            public bool Overflowed { get; private set; }
            public void Abort() => _aborted = true;
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => inner.CanWrite;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
            public override void Flush()
            {
                if (Overflowed || _aborted) return;
                inner.Flush();
            }
            public override Task FlushAsync(CancellationToken cancellationToken) =>
                Overflowed || _aborted ? Task.CompletedTask : inner.FlushAsync(cancellationToken);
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
                if (Overflowed || _aborted) return;
                try { inner.Write(buffer); }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
            }
            public override void WriteByte(byte value)
            {
                if (Overflowed || _aborted) return;
                try { inner.WriteByte(value); }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Overflowed || _aborted) return ValueTask.CompletedTask;
                ValueTask vt;
                try { vt = inner.WriteAsync(buffer, cancellationToken); }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
                return vt.IsCompletedSuccessfully ? vt : AwaitOverflowAsync(vt);
            }
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                ValidateBufferArguments(buffer, offset, count);
                return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            }
            private async ValueTask AwaitOverflowAsync(ValueTask vt)
            {
                try { await vt.ConfigureAwait(false); }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
