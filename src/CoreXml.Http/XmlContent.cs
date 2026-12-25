using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Http;

/// <summary>
/// Provides HTTP content based on XML serialized by <see cref="XmlSerializer"/>.
/// </summary>
public sealed class XmlContent : HttpContent
{
    private readonly XmlSerializerOptions? _options;
    private readonly XmlSerializerContext? _context;

    /// <summary>Gets the object to serialize as XML.</summary>
    public object? Value { get; }

    /// <summary>Gets the declared serialization type of <see cref="Value"/>.</summary>
    public Type ObjectType { get; }

    /// <summary>Gets the optional serializer options used when no <see cref="Context"/> is provided.</summary>
    public XmlSerializerOptions? Options => _options;

    /// <summary>Gets the optional source-generated serializer context.</summary>
    public XmlSerializerContext? Context => _context;

    private XmlContent(
        object? inputValue,
        Type inputType,
        MediaTypeHeaderValue? mediaType,
        XmlSerializerOptions? options,
        XmlSerializerContext? context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        if (inputValue is not null && !inputType.IsAssignableFrom(inputValue.GetType()))
        {
            throw new ArgumentException(
                $"The value's runtime type '{inputValue.GetType()}' must be assignable to the specified type '{inputType}'.",
                nameof(inputType));
        }

        Value = inputValue;
        ObjectType = inputType;
        _options = options;
        _context = context;
        Headers.ContentType = mediaType is null
            ? XmlHttpHelpers.GetDefaultMediaType()
            : CloneMediaType(mediaType);
    }

    /// <summary>Creates a new <see cref="XmlContent"/> instance for <paramref name="inputValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static XmlContent Create<T>(
        T inputValue,
        MediaTypeHeaderValue? mediaType = null,
        XmlSerializerOptions? options = null) =>
        new(inputValue, typeof(T), mediaType, options, context: null);

    /// <summary>Creates a new <see cref="XmlContent"/> instance for <paramref name="inputValue"/> and <paramref name="inputType"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static XmlContent Create(
        object? inputValue,
        Type inputType,
        MediaTypeHeaderValue? mediaType = null,
        XmlSerializerOptions? options = null) =>
        new(inputValue, inputType, mediaType, options, context: null);

    /// <summary>Creates a new <see cref="XmlContent"/> instance using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static XmlContent Create<T>(
        T inputValue,
        XmlSerializerContext context,
        MediaTypeHeaderValue? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(inputValue, typeof(T), mediaType, options: null, context);
    }

    /// <summary>Creates a new <see cref="XmlContent"/> instance using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static XmlContent Create(
        object? inputValue,
        Type inputType,
        XmlSerializerContext context,
        MediaTypeHeaderValue? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(inputValue, inputType, mediaType, options: null, context);
    }

    /// <inheritdoc />
    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Factory methods on XmlContent are annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Factory methods on XmlContent are annotated with RequiresDynamicCode.")]
    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        (Encoding? targetEncoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(Headers.ContentType?.CharSet);
        if (kind == XmlTransportCharsetKind.Utf8)
        {
            if (_context is not null)
            {
                Serializer.Serialize(stream, Value, ObjectType, _context);
            }
            else
            {
                Serializer.Serialize(stream, Value, ObjectType, _options);
            }

            return;
        }

        if (TryCustomDocument(out string? xml))
        {
            WriteEncoded(stream, targetEncoding!, kind, xml, cancellationToken);
            return;
        }

        using var sink = XmlEncoding.CreateTranscodingWriteStream(
            stream,
            targetEncoding!,
            emitPreamble: ShouldEmitPreamble(targetEncoding!, kind),
            synchronous: true,
            cancellationToken);
        if (_context is not null)
        {
            Serializer.Serialize(sink, Value, ObjectType, _context);
        }
        else
        {
            Serializer.Serialize(sink, Value, ObjectType, _options);
        }
        sink.Finish();
    }

    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Factory methods on XmlContent are annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Factory methods on XmlContent are annotated with RequiresDynamicCode.")]
    protected override async Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        (Encoding? targetEncoding, XmlTransportCharsetKind kind) = XmlHttpHelpers.ResolveCharset(Headers.ContentType?.CharSet);
        if (kind == XmlTransportCharsetKind.Utf8)
        {
            if (_context is not null)
            {
                await Serializer.SerializeAsync(stream, Value, ObjectType, _context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            else
            {
                await Serializer.SerializeAsync(stream, Value, ObjectType, _options, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            }

            return;
        }

        if (TryCustomDocument(out string? xml))
        {
            await WriteEncodedAsync(stream, targetEncoding!, kind, xml, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            return;
        }

        using var sink = XmlEncoding.CreateTranscodingWriteStream(
            stream,
            targetEncoding!,
            emitPreamble: ShouldEmitPreamble(targetEncoding!, kind),
            synchronous: false,
            cancellationToken);
        if (_context is not null)
            await Serializer.SerializeAsync(sink, Value, ObjectType, _context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        else
            await Serializer.SerializeAsync(sink, Value, ObjectType, _options, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await sink.FinishAsync(cancellationToken).ConfigureAwait(false);
    }

    // Preserve documents supplied directly by handwritten string-only contexts.
    // Direct [XmlSerializable] registrations must never
    // materialize the optional string representation on this route.
    private bool TryCustomDocument([NotNullWhen(true)] out string? xml)
    {
        xml = null;
        if (_context is null || _context.GetType().IsDefined(typeof(XmlSerializableAttribute), inherit: false))
            return false;
        if (ObjectType == typeof(void) || ObjectType.IsByRef || ObjectType.IsPointer ||
            ObjectType.IsByRefLike || ObjectType.IsFunctionPointer || ObjectType.ContainsGenericParameters)
        {
            throw new NotSupportedException($"'{ObjectType}' cannot be used as an XML metadata root.");
        }
        return _context.TrySerializeToString(ObjectType, Value, out xml) && xml is not null;
    }

    private static readonly ReadOnlyMemory<byte> s_utf16LePreamble = new byte[] { 0xFF, 0xFE };
    private static readonly ReadOnlyMemory<byte> s_utf16BePreamble = new byte[] { 0xFE, 0xFF };
    private static readonly ReadOnlyMemory<byte> s_utf8Preamble = new byte[] { 0xEF, 0xBB, 0xBF };

    private const int MaxEncodedBytes = 16 * 1024;
    private const int MaxInputChars = MaxEncodedBytes / sizeof(char);

    private static bool ShouldEmitPreamble(Encoding encoding, XmlTransportCharsetKind kind) =>
        kind == XmlTransportCharsetKind.Utf16Ambiguous ||
        (encoding.CodePage == 12000 && encoding.Preamble.Length == 4);

    private static void WriteEncoded(
        Stream stream,
        Encoding encoding,
        XmlTransportCharsetKind kind,
        string xml,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ShouldEmitPreamble(encoding, kind))
        {
            stream.Write(encoding.Preamble);
            cancellationToken.ThrowIfCancellationRequested();
        }

        byte[]? buffer = RentEncodingBuffer(encoding, xml, out Encoder? encoder);
        if (buffer is null) return;

        try
        {
            int offset = 0;
            bool completed;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = EncodeChunk(encoding, encoder, xml, buffer, ref offset, out completed);
                if (count != 0)
                {
                    stream.Write(buffer, 0, count);
                }
            } while (!completed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static async Task WriteEncodedAsync(
        Stream stream,
        Encoding encoding,
        XmlTransportCharsetKind kind,
        string xml,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ShouldEmitPreamble(encoding, kind))
        {
            await WritePreambleAsync(stream, encoding, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        byte[]? buffer = RentEncodingBuffer(encoding, xml, out Encoder? encoder);
        if (buffer is null) return;

        try
        {
            int offset = 0;
            bool completed;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = EncodeChunk(encoding, encoder, xml, buffer, ref offset, out completed);
                if (count != 0)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
            } while (!completed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static ValueTask WritePreambleAsync(
        Stream stream,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> preamble = encoding.Preamble;
        if (preamble.IsEmpty)
        {
            return ValueTask.CompletedTask;
        }

        if (preamble.SequenceEqual(s_utf16LePreamble.Span))
        {
            return stream.WriteAsync(s_utf16LePreamble, cancellationToken);
        }

        if (preamble.SequenceEqual(s_utf16BePreamble.Span))
        {
            return stream.WriteAsync(s_utf16BePreamble, cancellationToken);
        }

        if (preamble.SequenceEqual(s_utf8Preamble.Span))
        {
            return stream.WriteAsync(s_utf8Preamble, cancellationToken);
        }

        return WriteRentedPreambleAsync(stream, encoding, preamble.Length, cancellationToken);
    }

    private static async ValueTask WriteRentedPreambleAsync(
        Stream stream,
        Encoding encoding,
        int preambleLength,
        CancellationToken cancellationToken)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(preambleLength);
        try
        {
            int length = CopyPreamble(encoding, rented);
            await stream.WriteAsync(rented.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static int CopyPreamble(Encoding encoding, byte[] destination)
    {
        ReadOnlySpan<byte> preamble = encoding.Preamble;
        preamble.CopyTo(destination);
        return preamble.Length;
    }

    private static byte[]? RentEncodingBuffer(Encoding encoding, string xml, out Encoder? encoder)
    {
        // Validate the entire string before any body bytes escape. Only generic UTF-16
        // has already written its preamble, preserving the prefix on fallback failure.
        int byteCount = encoding.GetByteCount(xml);
        encoder = byteCount > MaxEncodedBytes ? encoding.GetEncoder() : null;
        return byteCount == 0 ? null : ArrayPool<byte>.Shared.Rent(Math.Min(byteCount, MaxEncodedBytes));
    }

    private static int EncodeChunk(
        Encoding encoding,
        Encoder? encoder,
        string xml,
        byte[] buffer,
        ref int offset,
        out bool completed)
    {
        if (encoder is null)
        {
            completed = true;
            return encoding.GetBytes(xml.AsSpan(), buffer.AsSpan());
        }

        int remaining = xml.Length - offset;
        int length = Math.Min(remaining, MaxInputChars);
        bool flush = length == remaining;
        encoder.Convert(xml.AsSpan(offset, length), buffer.AsSpan(0, Math.Min(buffer.Length, MaxEncodedBytes)),
            flush, out int charsUsed, out int bytesUsed, out bool converted);
        offset += charsUsed;
        // A stateful encoder may need another call after consuming the last character.
        completed = flush && converted;
        if (!completed && charsUsed == 0 && bytesUsed == 0)
        {
            throw new InvalidOperationException("The character encoder made no progress.");
        }
        return bytesUsed;
    }

    private static MediaTypeHeaderValue CloneMediaType(MediaTypeHeaderValue mediaType) =>
        (MediaTypeHeaderValue)((ICloneable)mediaType).Clone();
}
