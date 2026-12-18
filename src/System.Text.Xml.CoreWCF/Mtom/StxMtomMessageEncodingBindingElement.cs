// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Xml.Mtom;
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
        private readonly string _boundary;
        private readonly string _contentType;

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
            _boundary = string.Create(CultureInfo.InvariantCulture, $"uuid:{Guid.NewGuid()}+id=1");
            _contentType = string.Create(
                CultureInfo.InvariantCulture,
                $"multipart/related; type=\"application/xop+xml\";start=\"<{_startContentId}>\";boundary=\"{_boundary}\";start-info=\"{_startInfo}\"");
        }

        public override string ContentType => _contentType;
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

            byte[] copy = new byte[buffer.Count];
            Buffer.BlockCopy(buffer.Array, buffer.Offset, copy, 0, buffer.Count);
            bufferManager?.ReturnBuffer(buffer.Array);

            var ms = new MemoryStream(copy, writable: false);
            XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, _readerQuotas);
            return Message.CreateMessage(reader, int.MaxValue, _messageVersion);
        }

        public override async Task<Message> ReadMessageAsync(Stream stream, int maxSizeOfHeaders, string contentType)
        {
            ArgumentNullException.ThrowIfNull(stream);

            if (XmlMtomPackageReader.IsMtomContentType(contentType))
            {
                XmlMtomPackageReader package = await XmlMtomPackageReader.ReadAsync(stream, contentType, _limits).ConfigureAwait(false);
                return CreateMtomMessage(package, maxSizeOfHeaders);
            }

            long maxBytes = _limits.MaxRootXmlBytes;
            if (stream.CanSeek)
            {
                long remaining = stream.Length - stream.Position;
                if (remaining > maxBytes)
                    throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"Message size ({remaining}) exceeds MaxRootXmlBytes ({maxBytes})."));
            }

            int initialCapacity = stream.CanSeek
                ? (int)Math.Min(Math.Max(stream.Length - stream.Position, 0), maxBytes)
                : 4096;
            var owned = new MemoryStream(initialCapacity);
            byte[] copyBuffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                long total = 0;
                while (true)
                {
                    int read = await stream.ReadAsync(copyBuffer.AsMemory(0, 16 * 1024)).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    total += read;
                    if (total > maxBytes)
                        throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"Message size ({total}) exceeds MaxRootXmlBytes ({maxBytes})."));
                    owned.Write(copyBuffer, 0, read);
                }

                owned.Position = 0;
                XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(owned, _readerQuotas);
                return Message.CreateMessage(reader, maxSizeOfHeaders, _messageVersion);
            }
            catch
            {
                owned.Dispose();
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copyBuffer);
            }
        }

        public override ArraySegment<byte> WriteMessage(Message message, int maxMessageSize, BufferManager bufferManager, int messageOffset)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(bufferManager);
            ArgumentOutOfRangeException.ThrowIfNegative(maxMessageSize);

            using var ms = new MemoryStream();
            using (var bounded = new BoundedWriteStream(ms, maxMessageSize))
            {
                WriteMtomPackageSync(message, bounded);
            }

            int totalLength = checked((int)ms.Length);
            byte[] buffer = bufferManager.TakeBuffer(totalLength + messageOffset);
            Buffer.BlockCopy(ms.GetBuffer(), 0, buffer, messageOffset, totalLength);
            return new ArraySegment<byte>(buffer, messageOffset, totalLength);
        }

        public override async Task WriteMessageAsync(Message message, Stream stream)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(stream);

            var package = new XmlMtomPackageWriter(stream, _startInfo, _boundary, _startContentId, _limits, leaveOpen: true);
            await using (package.ConfigureAwait(false))
            {
                // Serialize the bounded SOAP XML Infoset (containing lightweight <xop:Include/> references)
                // into a pooled buffer stream so XmlDictionaryWriter never triggers synchronous I/O on Kestrel's
                // HttpResponseStream (where AllowSynchronousIO defaults to false), then stream root XML
                // and all queued binary attachments asynchronously.
                using var rootBuffer = new PooledBufferStream(_limits.MaxRootXmlBytes);
                using (XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootBuffer, _writeEncoding, ownsStream: false))
                using (var mtomWriter = new StxMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes))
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

        private void WriteMtomPackageSync(Message message, Stream stream)
        {
            using var package = new XmlMtomPackageWriter(stream, _startInfo, _boundary, _startContentId, _limits, leaveOpen: true);
            using (Stream rootStream = package.OpenRootXmlStream())
            {
                using XmlDictionaryWriter innerWriter = XmlDictionaryWriter.CreateTextWriter(rootStream, _writeEncoding, ownsStream: false);
                using var mtomWriter = new StxMtomXmlDictionaryWriter(innerWriter, package, _thresholdBytes);
                message.WriteMessage(mtomWriter);
                mtomWriter.Flush();
            }
            package.Complete();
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

        private sealed class BoundedWriteStream(Stream inner, int maxBytes) : Stream
        {
            private long _written;

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _written;
            public override long Position
            {
                get => _written;
                set => throw new NotSupportedException();
            }

            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                ValidateBufferArguments(buffer, offset, count);
                EnsureCapacity(count);
                inner.Write(buffer, offset, count);
                _written += count;
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                EnsureCapacity(buffer.Length);
                inner.Write(buffer);
                _written += buffer.Length;
            }

            public override void WriteByte(byte value)
            {
                EnsureCapacity(1);
                inner.WriteByte(value);
                _written++;
            }

            private void EnsureCapacity(int count)
            {
                long next = _written + count;
                if (next > maxBytes)
                    throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"MTOM message size ({next}) exceeds maxMessageSize ({maxBytes})."));
            }
        }

        private sealed class PooledBufferStream(int maxBytes) : Stream
        {
            private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(Math.Min(Math.Max(maxBytes, 256), 16 * 1024));
            private int _length;

            public ReadOnlyMemory<byte> WrittenMemory => _buffer is null ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, _length);
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _length;
            public override long Position
            {
                get => _length;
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
                if (buffer.IsEmpty)
                    return;
                EnsureSpace(buffer.Length);
                buffer.CopyTo(_buffer.AsSpan(_length));
                _length += buffer.Length;
            }

            public override void WriteByte(byte value)
            {
                EnsureSpace(1);
                _buffer![_length++] = value;
            }

            private void EnsureSpace(int count)
            {
                ObjectDisposedException.ThrowIf(_buffer is null, this);
                long next = (long)_length + count;
                if (next > maxBytes)
                    throw new QuotaExceededException(string.Create(CultureInfo.InvariantCulture, $"MTOM root XML size ({next}) exceeds MaxRootXmlBytes ({maxBytes})."));
                if (next <= _buffer.Length)
                    return;

                int target = (int)Math.Min(maxBytes, Math.Max((long)_buffer.Length * 2, next));
                byte[] grown = ArrayPool<byte>.Shared.Rent(target);
                _buffer.AsSpan(0, _length).CopyTo(grown);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = grown;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _buffer is not null)
                {
                    byte[] toReturn = _buffer;
                    _buffer = null;
                    ArrayPool<byte>.Shared.Return(toReturn);
                }
                base.Dispose(disposing);
            }
        }
    }
}
