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
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<T?> ReadFromXmlAsync<T>(
        this HttpContent content,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromXmlCoreAsync<T>(content, options: null, context, cancellationToken);
    }

    /// <summary>Reads the HTTP content and deserializes it from XML into <paramref name="type"/> using a source-generated context.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> ReadFromXmlAsync(
        this HttpContent content,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromXmlCoreAsync(content, type, options: null, context, cancellationToken);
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

        int eqIdx = decl.IndexOf('=', encIdx);
        if (eqIdx < 0)
        {
            return xml;
        }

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
        int qEnd = decl.IndexOf(quote, qStart + 1);
        if (qEnd < 0)
        {
            return xml;
        }

        return string.Concat(xml.AsSpan(0, qStart + 1), "UTF-8", xml.AsSpan(qEnd));
    }
}
