// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Mtom;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Streaming MTOM/XOP <see cref="MessageEncodingBindingElement"/> backed by <see cref="XmlMtomPackageWriter"/>
    /// and <see cref="XmlMtomPackageReader"/>. Externalizes binary and <see cref="Stream"/> payloads above
    /// <see cref="MtomThresholdBytes"/> into MIME <c>multipart/related</c> attachments without buffering
    /// multi-megabyte attachments in managed memory.
    /// </summary>
    public sealed class StxMtomMessageEncodingBindingElement : MessageEncodingBindingElement
    {
        private MessageVersion _messageVersion;
        private Encoding _writeEncoding;
        private int _mtomThresholdBytes = XmlXopLimits.DefaultMtomThresholdBytes;
        private XmlXopLimits _limits = new();
        private XmlDictionaryReaderQuotas _readerQuotas = new();

        /// <summary>Initializes a new <see cref="StxMtomMessageEncodingBindingElement"/> using SOAP 1.2 WS-Addressing 1.0 and UTF-8.</summary>
        public StxMtomMessageEncodingBindingElement()
            : this(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
        {
        }

        /// <summary>Initializes a new <see cref="StxMtomMessageEncodingBindingElement"/> with the specified SOAP version and encoding.</summary>
        public StxMtomMessageEncodingBindingElement(MessageVersion messageVersion, Encoding writeEncoding)
        {
            _messageVersion = messageVersion ?? throw new ArgumentNullException(nameof(messageVersion));
            _writeEncoding = writeEncoding ?? throw new ArgumentNullException(nameof(writeEncoding));
        }

        private StxMtomMessageEncodingBindingElement(StxMtomMessageEncodingBindingElement other)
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
            return new StxMtomMessageEncoderFactory(_messageVersion, _writeEncoding, _mtomThresholdBytes, _limits.Clone(), quotasCopy);
        }

        /// <inheritdoc />
        public override BindingElement Clone() => new StxMtomMessageEncodingBindingElement(this);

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

    internal sealed class StxMtomMessageEncoderFactory : MessageEncoderFactory
    {
        private readonly MessageVersion _messageVersion;
        private readonly StxMtomMessageEncoder _encoder;

        public StxMtomMessageEncoderFactory(
            MessageVersion messageVersion,
            Encoding writeEncoding,
            int thresholdBytes,
            XmlXopLimits limits,
            XmlDictionaryReaderQuotas readerQuotas)
        {
            _messageVersion = messageVersion;
            _encoder = new StxMtomMessageEncoder(messageVersion, writeEncoding, thresholdBytes, limits, readerQuotas);
        }

        public override MessageEncoder Encoder => _encoder;
        public override MessageVersion MessageVersion => _messageVersion;
    }

    internal sealed class StxMtomMessageEncoder : MessageEncoder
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

        public StxMtomMessageEncoder(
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
            string.Create(
                CultureInfo.InvariantCulture,
                $"multipart/related; type=\"application/xop+xml\";start=\"<{_startContentId}>\";boundary=\"{boundary}\";start-info=\"{_startInfo}\"");

        private static string CreateCsprngBoundary()
        {
            Span<byte> random = stackalloc byte[24];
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
            var pooled = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: false, maxBytes);
            bool ownershipTransferred = false;
            try
            {
                if (!await pooled.TryReadFromAsync(stream).ConfigureAwait(false))
                    throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"Message size exceeds MaxRootXmlBytes ({maxBytes})."));

                if (!MemoryMarshal.TryGetArray(pooled.WrittenMemory, out ArraySegment<byte> segment) || segment.Array is null)
                    throw new InvalidOperationException("Pooled buffer is not array-backed.");

                XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(
                    segment.Array,
                    segment.Offset,
                    segment.Count,
                    encoding: null,
                    _readerQuotas,
                    onClose: _ => pooled.Dispose());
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
                    pooled.Dispose();
                throw;
            }
        }

        public override ArraySegment<byte> WriteMessage(Message message, int maxMessageSize, BufferManager bufferManager, int messageOffset)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(bufferManager);
            ArgumentOutOfRangeException.ThrowIfNegative(maxMessageSize);

            using var buffer = new PooledBufferStream(maxMessageSize, "maxMessageSize");
            WriteMtomPackageSync(message, buffer);

            ReadOnlySpan<byte> written = buffer.WrittenSpan;
            byte[] rented = bufferManager.TakeBuffer(written.Length + messageOffset);
            written.CopyTo(rented.AsSpan(messageOffset));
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
            var package = new XmlMtomPackageWriter(stream, _startInfo, boundary, _startContentId, _limits, leaveOpen: true);
            StxMtomXmlDictionaryWriter? mtomWriter = null;
            try
            {
                await using (package.ConfigureAwait(false))
                {
                    // Serialize the bounded SOAP XML Infoset (containing lightweight <xop:Include/> references)
                    // into a pooled buffer stream so XmlDictionaryWriter never triggers synchronous I/O on Kestrel's
                    // HttpResponseStream (where AllowSynchronousIO defaults to false), then stream root XML
                    // and all queued binary attachments asynchronously.
                    using var rootBuffer = new PooledBufferStream(_limits.MaxRootXmlBytes);
                    using (XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootBuffer, _writeEncoding, ownsStream: false))
                    using (mtomWriter = new StxMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes, returnRentedOnDispose: false))
                    {
                        message.WriteMessage(mtomWriter);
                        mtomWriter.Flush();
                    }

                    Stream rootStream = await package.OpenRootXmlStreamAsync().ConfigureAwait(false);
                    await using (rootStream.ConfigureAwait(false))
                    {
                        await rootStream.WriteAsync(rootBuffer.WrittenMemory).ConfigureAwait(false);
                    }
                    await package.CompleteAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                mtomWriter?.ReturnRentedBuffers();
            }
        }

        private void WriteMtomPackageSync(Message message, Stream stream)
        {
            string boundary = TakeBoundaryForWrite();
            using var package = new XmlMtomPackageWriter(stream, _startInfo, boundary, _startContentId, _limits, leaveOpen: true);
            StxMtomXmlDictionaryWriter? mtomWriter = null;
            try
            {
                using (Stream rootStream = package.OpenRootXmlStream())
                {
                    using XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootStream, _writeEncoding, ownsStream: false);
                    using (mtomWriter = new StxMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes, returnRentedOnDispose: false))
                    {
                        message.WriteMessage(mtomWriter);
                        mtomWriter.Flush();
                    }
                }
                package.Complete();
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
            try
            {
                rootStream = package.CreateRootXmlStream();
                innerReader = XmlDictionaryReader.CreateTextReader(rootStream, _readerQuotas);
                var mtomReader = new StxMtomXmlDictionaryReader(innerReader, package, rootStream);
                return Message.CreateMessage(mtomReader, maxSizeOfHeaders, _messageVersion);
            }
            catch
            {
                innerReader?.Dispose();
                rootStream?.Dispose();
                package.Dispose();
                throw;
            }
        }

        private sealed class PooledBufferStream(int maxBytes, string limitName = "MaxRootXmlBytes") : Stream
        {
            private readonly XmlPooledBufferWriter? _writer = maxBytes > 0
                ? new XmlPooledBufferWriter(Math.Min(Math.Max(maxBytes, 256), 16 * 1024), zeroBuffersOnDispose: false, maxBytes)
                : null;
            private bool _disposed;

            public ReadOnlySpan<byte> WrittenSpan => _disposed || _writer is null ? ReadOnlySpan<byte>.Empty : _writer.WrittenSpan;
            public ReadOnlyMemory<byte> WrittenMemory => _disposed || _writer is null ? ReadOnlyMemory<byte>.Empty : _writer.WrittenMemory;
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _disposed || _writer is null ? 0 : _writer.WrittenCount;
            public override long Position
            {
                get => Length;
                set => throw new NotSupportedException();
            }

            public override void Flush() { }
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
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (buffer.IsEmpty)
                    return;
                if (_writer is null)
                    ThrowQuotaExceeded(buffer.Length);
                try
                {
                    buffer.CopyTo(_writer.GetSpan(buffer.Length));
                    _writer.Advance(buffer.Length);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                {
                    ThrowQuotaExceeded((long)_writer.WrittenCount + buffer.Length);
                }
            }

            public override void WriteByte(byte value)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_writer is null)
                    ThrowQuotaExceeded(1);
                try
                {
                    _writer.GetSpan(1)[0] = value;
                    _writer.Advance(1);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                {
                    ThrowQuotaExceeded((long)_writer.WrittenCount + 1);
                }
            }

            [DoesNotReturn]
            private void ThrowQuotaExceeded(long attemptedSize) =>
                throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"MTOM buffer size ({attemptedSize}) exceeds {limitName} ({maxBytes})."));

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_disposed)
                {
                    _disposed = true;
                    _writer?.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
