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
        CancellationToken methodCancellationToken,
        [EnumeratorCancellation] CancellationToken enumeratorCancellationToken = default)
    {
        using CancellationTokenSource? linkedCts =
            methodCancellationToken.CanBeCanceled && enumeratorCancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(methodCancellationToken, enumeratorCancellationToken)
                : null;
        CancellationToken effectiveToken = linkedCts?.Token
            ?? (enumeratorCancellationToken.CanBeCanceled ? enumeratorCancellationToken : methodCancellationToken);

        (Encoding? encoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(content.Headers.ContentType?.CharSet);

        Stream stream = await content.ReadAsStreamAsync(effectiveToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (kind == CharsetKind.Utf8)
            {
                await foreach (T? item in Serializer.DeserializeAsyncEnumerable<T>(stream, options, effectiveToken).ConfigureAwait(false))
                {
                    yield return item;
                }

                yield break;
            }

            string decoded = await ReadStrictDecodedStringAsync(stream, encoding!, kind, effectiveToken).ConfigureAwait(false);
            string normalized = StripXmlEncodingPseudoAttribute(decoded);
            using var utf8Stream = new MemoryStream(Encoding.UTF8.GetBytes(normalized), writable: false);
            await foreach (T? item in Serializer.DeserializeAsyncEnumerable<T>(utf8Stream, options, effectiveToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
    }

    // Bounded threshold for single-buffer contiguous reads when HTTP Content-Length is known.
    // Payloads above this threshold or using chunked transfer encoding stay 100% incrementally streamed via PipeReader.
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

            string text = await ReadStrictDecodedStringAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return Serializer.Deserialize<T>(text, context);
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

            string text = await ReadStrictDecodedStringAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return Serializer.Deserialize(text, type, context);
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

            string text = await ReadStrictDecodedStringAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return context is not null
                ? Serializer.Deserialize<T>(text, context)
                : Serializer.Deserialize<T>(text, options);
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

            string text = await ReadStrictDecodedStringAsync(stream, encoding!, kind, cancellationToken).ConfigureAwait(false);
            return context is not null
                ? Serializer.Deserialize(text, type, context)
                : Serializer.Deserialize(text, type, options);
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

    private static async Task<string> ReadStrictDecodedStringAsync(
        Stream source,
        Encoding strictEncoding,
        CharsetKind kind,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        ReadOnlySpan<byte> bytes = buffer.TryGetBuffer(out ArraySegment<byte> seg)
            ? seg.AsSpan()
            : buffer.ToArray();

        if (kind == CharsetKind.Utf16Ambiguous)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes[2..]);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes[2..]);
            }

            return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes);
        }

        if (kind == CharsetKind.Utf16Le)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                throw new XmlProcessingException("UTF-16BE BOM conflicts with Content-Type charset 'utf-16le'.");
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                bytes = bytes[2..];
            }

            return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes);
        }

        if (kind == CharsetKind.Utf16Be)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                throw new XmlProcessingException("UTF-16LE BOM conflicts with Content-Type charset 'utf-16be'.");
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                bytes = bytes[2..];
            }

            return new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes);
        }

        return strictEncoding.GetString(bytes);
    }

    private static string StripXmlEncodingPseudoAttribute(string xml)
    {
        if (!xml.StartsWith("<?xml", StringComparison.Ordinal))
        {
            return xml;
        }

        int end = xml.IndexOf("?>", StringComparison.Ordinal);
        if (end < 0)
        {
            return xml;
        }

        // Replace encoding="..." / encoding='...' with UTF-8 after already strictly decoding from the HTTP charset.
        string decl = xml[..end];
        int encIdx = decl.IndexOf("encoding", StringComparison.Ordinal);
        if (encIdx < 0)
        {
            return xml;
        }

        int eqOffset = decl.AsSpan(encIdx).IndexOf('=');
        if (eqOffset < 0)
        {
            return xml;
        }
        int eqIdx = encIdx + eqOffset;

        int qStart = eqIdx + 1;
        while (qStart < decl.Length && char.IsWhiteSpace(decl[qStart]))
        {
            qStart++;
        }

        if (qStart >= decl.Length || decl[qStart] is not ('"' or '\''))
        {
            return xml;
        }

        char quote = decl[qStart];
        int qEndOffset = decl.AsSpan(qStart + 1).IndexOf(quote);
        if (qEndOffset < 0)
        {
            return xml;
        }
        int qEnd = qStart + 1 + qEndOffset;

        return string.Concat(xml.AsSpan(0, qStart + 1), "UTF-8", xml.AsSpan(qEnd));
    }
}
