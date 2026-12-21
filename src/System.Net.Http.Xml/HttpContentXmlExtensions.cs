using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

namespace System.Net.Http.Xml;

/// <summary>
/// Extension methods to read and deserialize XML from <see cref="HttpContent"/>.
/// </summary>
public static class HttpContentXmlExtensions
{
    /// <summary>Reads the HTTP content and deserializes it from XML into <typeparamref name="T"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<T?> ReadFromXmlAsync<T>(
        this HttpContent content,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReadFromXmlCoreAsync<T>(content, options, context: null, cancellationToken);
    }

    /// <summary>Reads the HTTP content and deserializes it from XML into <paramref name="type"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> ReadFromXmlAsync(
        this HttpContent content,
        Type type,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(type);
        return ReadFromXmlCoreAsync(content, type, options, context: null, cancellationToken);
    }

    /// <summary>Reads the HTTP content and deserializes it from XML into <typeparamref name="T"/> using a source-generated context.</summary>
    public static Task<T?> ReadFromXmlAsync<T>(
        this HttpContent content,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromXmlContextCoreAsync<T>(content, context, cancellationToken);
    }

    /// <summary>Reads the HTTP content and deserializes it from XML into <paramref name="type"/> using a source-generated context.</summary>
    public static Task<object?> ReadFromXmlAsync(
        this HttpContent content,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromXmlContextCoreAsync(content, type, context, cancellationToken);
    }

    /// <summary>Reads the HTTP content and streams scalar XML items as an <see cref="IAsyncEnumerable{T}"/>.</summary>
    /// <remarks>Decoding is incremental. A later read can fail after earlier items were returned.
    /// Read to completion to validate the entire document. Disposing early leaves the suffix unchecked.</remarks>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static IAsyncEnumerable<T?> ReadFromXmlAsAsyncEnumerable<T>(
        this HttpContent content,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReadFromXmlAsAsyncEnumerableCore<T>(content, options, cancellationToken);
    }

    /// <summary>Reads the HTTP content and streams XML items as an <see cref="IAsyncEnumerable{T}"/> using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    /// <remarks>Decoding is incremental. A later read can fail after earlier items were returned.
    /// Read to completion to validate the entire document. Disposing early leaves the suffix unchecked.</remarks>
    public static IAsyncEnumerable<T?> ReadFromXmlAsAsyncEnumerable<T>(
        this HttpContent content,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromXmlAsAsyncEnumerableContextCore<T>(content, context, cancellationToken);
    }

    private static async IAsyncEnumerable<T?> ReadFromXmlAsAsyncEnumerableContextCore<T>(
        HttpContent content,
        XmlSerializerContext context,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            using Stream? decoded = kind != XmlTransportCharsetKind.Utf8 ? Decode(stream, encoding!, kind) :
                encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
            await foreach (T? item in Serializer.DeserializeAsyncEnumerable<T>(decoded ?? stream, context, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async IAsyncEnumerable<T?> ReadFromXmlAsAsyncEnumerableCore<T>(
        HttpContent content,
        XmlSerializerOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The compiler links a distinct GetAsyncEnumerator token to the method token.
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            using Stream? decoded = kind != XmlTransportCharsetKind.Utf8 ? Decode(stream, encoding!, kind) :
                encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
            await foreach (T? item in Serializer.DeserializeAsyncEnumerable<T>(decoded ?? stream, options, cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
    }

    private static Stream Decode(Stream stream, Encoding encoding, XmlTransportCharsetKind kind) =>
        XmlEncoding.CreateTranscodingReadStream(stream, encoding, isTransportEncoding: true, explicitEndian: kind is XmlTransportCharsetKind.Utf16LittleEndian or XmlTransportCharsetKind.Utf16BigEndian);

    // Bounded threshold for single-buffer contiguous reads when HTTP Content-Length is known.
    // Larger or chunked UTF-8 payloads go to the normal async reader.
    private const int ContiguousReadThresholdBytes = 128 * 1024;

    private static async Task<T?> ReadFromXmlContextCoreAsync<T>(
        HttpContent content,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == XmlTransportCharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context.Options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && CanUseContiguous(rented.AsSpan(0, read), encoding, context.Options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return Serializer.Deserialize<T>(rented.AsSpan(0, read), context);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        using var labelled = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(prefixed);
                        return await Serializer.DeserializeAsync<T>((Stream?)labelled ?? prefixed, context, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    }
                }

                using var utf8 = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
                return await Serializer.DeserializeAsync<T>(utf8 ?? stream, context, cancellationToken).ConfigureAwait(false);
            }

            using var decoded = Decode(stream, encoding!, kind);
            return await Serializer.DeserializeAsync<T>(decoded, context, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<object?> ReadFromXmlContextCoreAsync(
        HttpContent content,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == XmlTransportCharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context.Options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && CanUseContiguous(rented.AsSpan(0, read), encoding, context.Options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return Serializer.Deserialize(rented.AsSpan(0, read), type, context);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        using var labelled = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(prefixed);
                        return await Serializer.DeserializeAsync((Stream?)labelled ?? prefixed, type, context, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    }
                }

                using var utf8 = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
                return await Serializer.DeserializeAsync(utf8 ?? stream, type, context, cancellationToken).ConfigureAwait(false);
            }

            using var decoded = Decode(stream, encoding!, kind);
            return await Serializer.DeserializeAsync(decoded, type, context, cancellationToken).ConfigureAwait(false);
        }
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<T?> ReadFromXmlCoreAsync<T>(
        HttpContent content,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == XmlTransportCharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context?.Options ?? options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && CanUseContiguous(rented.AsSpan(0, read), encoding, context?.Options ?? options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return context is not null
                                ? Serializer.Deserialize<T>(rented.AsSpan(0, read), context)
                                : Serializer.Deserialize<T>(rented.AsSpan(0, read), options);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        using var labelled = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(prefixed);
                        return context is not null
                            ? await Serializer.DeserializeAsync<T>((Stream?)labelled ?? prefixed, context, cancellationToken).ConfigureAwait(false)
                            : await Serializer.DeserializeAsync<T>((Stream?)labelled ?? prefixed, options, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    }
                }

                using var utf8 = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
                return context is not null
                    ? await Serializer.DeserializeAsync<T>(utf8 ?? stream, context, cancellationToken).ConfigureAwait(false)
                    : await Serializer.DeserializeAsync<T>(utf8 ?? stream, options, cancellationToken).ConfigureAwait(false);
            }

            using var decoded = Decode(stream, encoding!, kind);
            return context is not null
                ? await Serializer.DeserializeAsync<T>(decoded, context, cancellationToken).ConfigureAwait(false)
                : await Serializer.DeserializeAsync<T>(decoded, options, cancellationToken).ConfigureAwait(false);
        }
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<object?> ReadFromXmlCoreAsync(
        HttpContent content,
        Type type,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == XmlTransportCharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context?.Options ?? options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && CanUseContiguous(rented.AsSpan(0, read), encoding, context?.Options ?? options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return context is not null
                                ? Serializer.Deserialize(rented.AsSpan(0, read), type, context)
                                : Serializer.Deserialize(rented.AsSpan(0, read), type, options);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        using var labelled = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(prefixed);
                        return context is not null
                            ? await Serializer.DeserializeAsync((Stream?)labelled ?? prefixed, type, context, cancellationToken).ConfigureAwait(false)
                            : await Serializer.DeserializeAsync((Stream?)labelled ?? prefixed, type, options, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    }
                }

                using var utf8 = encoding is null ? null : XmlEncoding.CreateUtf8TransportStream(stream);
                return context is not null
                    ? await Serializer.DeserializeAsync(utf8 ?? stream, type, context, cancellationToken).ConfigureAwait(false)
                    : await Serializer.DeserializeAsync(utf8 ?? stream, type, options, cancellationToken).ConfigureAwait(false);
            }

            using var decoded = Decode(stream, encoding!, kind);
            return context is not null
                ? await Serializer.DeserializeAsync(decoded, type, context, cancellationToken).ConfigureAwait(false)
                : await Serializer.DeserializeAsync(decoded, type, options, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool TryGetContiguousReadLimit(long? contentLength, XmlSerializerOptions? options, out int length)
    {
        if (contentLength is not (long cl and >= 1 and <= ContiguousReadThresholdBytes))
        {
            length = 0;
            return false;
        }
        if (options is not null)
        {
            if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0 || options.Converters.Count > 0)
            {
                length = 0;
                return false;
            }
            if (cl > options.MaxCharactersInDocument)
            {
                length = 0;
                return false;
            }
        }
        length = (int)cl;
        return true;
    }

    private static bool CanUseContiguous(ReadOnlySpan<byte> prefix, Encoding? label, XmlSerializerOptions? options)
    {
        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(prefix);
        if (detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom or
            XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom)
            return false;
        // Route ambiguous signatures or opt-in legacy declarations through
        // the labelled reader, keeping the usual contiguous UTF-8 path direct.
        return label is null || (!XmlEncoding.IsUtf16(detected) && !XmlEncoding.IsUtf32(detected) &&
            prefix is not [0, ..] &&
            prefix is not [0x4C, ..] &&
            !((options?.AllowLatin1AndWindows1252 == true ||
               options?.AllowAdditionalEncodings == true ||
               options?.EncodingProvider is not null) &&
              prefix.StartsWith("<?xml"u8)));
    }

    private sealed class PrefixedReadStream(byte[] prefix, int prefixLength, Stream inner) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int rem = prefixLength - _offset;
            if (rem > 0)
            {
                int copy = Math.Min(rem, buffer.Length);
                prefix.AsSpan(_offset, copy).CopyTo(buffer);
                _offset += copy;
                return copy;
            }
            return inner.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);
            int rem = prefixLength - _offset;
            if (rem > 0)
            {
                int copy = Math.Min(rem, buffer.Length);
                prefix.AsSpan(_offset, copy).CopyTo(buffer.Span);
                _offset += copy;
                return new ValueTask<int>(copy);
            }
            return inner.ReadAsync(buffer, cancellationToken);
        }
    }
}
