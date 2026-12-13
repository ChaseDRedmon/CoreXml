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
    /// <remarks>Explicit non-UTF-8 charsets require complete, strict decoding before the first item.
    /// The decoded document remains in memory until enumeration ends or the enumerator is disposed.</remarks>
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async IAsyncEnumerable<T?> ReadFromXmlAsAsyncEnumerableCore<T>(
        HttpContent content,
        XmlSerializerOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The compiler links a distinct GetAsyncEnumerator token to the method token.
        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            // Strictly validate non-UTF-8 input before exposing the first item.
            using DecodedXml? decoded = kind == CharsetKind.Utf8
                ? null
                : await DecodedXml.ReadAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            using Stream? replay = decoded?.OpenUtf8Replay();
            await foreach (T? item in Serializer.DeserializeAsyncEnumerable<T>(replay ?? stream, options, cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
    }

    // Bounded threshold for single-buffer contiguous reads when HTTP Content-Length is known.
    // Larger or chunked UTF-8 payloads go to the normal async reader.
    private const int ContiguousReadThresholdBytes = 128 * 1024;

    private static async Task<T?> ReadFromXmlContextCoreAsync<T>(
        HttpContent content,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == CharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context.Options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && !HasUtf16Bom(rented.AsSpan(0, read)))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return Serializer.Deserialize<T>(rented.AsSpan(0, read), context);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        return await Serializer.DeserializeAsync<T>(prefixed, context, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }

                return await Serializer.DeserializeAsync<T>(stream, context, cancellationToken).ConfigureAwait(false);
            }

            using DecodedXml text = await DecodedXml.ReadAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return Serializer.Deserialize<T>(text.Span, context);
        }
    }

    private static async Task<object?> ReadFromXmlContextCoreAsync(
        HttpContent content,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == CharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context.Options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && !HasUtf16Bom(rented.AsSpan(0, read)))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return Serializer.Deserialize(rented.AsSpan(0, read), type, context);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        return await Serializer.DeserializeAsync(prefixed, type, context, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }

                return await Serializer.DeserializeAsync(stream, type, context, cancellationToken).ConfigureAwait(false);
            }

            using DecodedXml text = await DecodedXml.ReadAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return Serializer.Deserialize(text.Span, type, context);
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
        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == CharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context?.Options ?? options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && !HasUtf16Bom(rented.AsSpan(0, read)))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return context is not null
                                ? Serializer.Deserialize<T>(rented.AsSpan(0, read), context)
                                : Serializer.Deserialize<T>(rented.AsSpan(0, read), options);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        return context is not null
                            ? await Serializer.DeserializeAsync<T>(prefixed, context, cancellationToken).ConfigureAwait(false)
                            : await Serializer.DeserializeAsync<T>(prefixed, options, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }

                return context is not null
                    ? await Serializer.DeserializeAsync<T>(stream, context, cancellationToken).ConfigureAwait(false)
                    : await Serializer.DeserializeAsync<T>(stream, options, cancellationToken).ConfigureAwait(false);
            }

            using DecodedXml text = await DecodedXml.ReadAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return context is not null
                ? Serializer.Deserialize<T>(text.Span, context)
                : Serializer.Deserialize<T>(text.Span, options);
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
        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == CharsetKind.Utf8)
            {
                if (TryGetContiguousReadLimit(content.Headers.ContentLength, context?.Options ?? options, out int len))
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(len + 1);
                    try
                    {
                        int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, len + 1), len + 1, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                        if (read <= len && !HasUtf16Bom(rented.AsSpan(0, read)))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return context is not null
                                ? Serializer.Deserialize(rented.AsSpan(0, read), type, context)
                                : Serializer.Deserialize(rented.AsSpan(0, read), type, options);
                        }
                        using var prefixed = new PrefixedReadStream(rented, read, stream);
                        return context is not null
                            ? await Serializer.DeserializeAsync(prefixed, type, context, cancellationToken).ConfigureAwait(false)
                            : await Serializer.DeserializeAsync(prefixed, type, options, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }

                return context is not null
                    ? await Serializer.DeserializeAsync(stream, type, context, cancellationToken).ConfigureAwait(false)
                    : await Serializer.DeserializeAsync(stream, type, options, cancellationToken).ConfigureAwait(false);
            }

            using DecodedXml text = await DecodedXml.ReadAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return context is not null
                ? Serializer.Deserialize(text.Span, type, context)
                : Serializer.Deserialize(text.Span, type, options);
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

    private static bool HasUtf16Bom(ReadOnlySpan<byte> prefix) =>
        prefix.Length >= 2 && ((prefix[0] == 0xFF && prefix[1] == 0xFE) || (prefix[0] == 0xFE && prefix[1] == 0xFF));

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
