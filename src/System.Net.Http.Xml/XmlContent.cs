using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

namespace System.Net.Http.Xml;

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
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static XmlContent Create<T>(
        T inputValue,
        XmlSerializerContext context,
        MediaTypeHeaderValue? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(inputValue, typeof(T), mediaType, options: null, context);
    }

    /// <summary>Creates a new <see cref="XmlContent"/> instance using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

        (Encoding? targetEncoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(Headers.ContentType?.CharSet);
        if (kind == CharsetKind.Utf8)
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

        string xml = _context is not null
            ? Serializer.Serialize(Value, ObjectType, _context)
            : Serializer.Serialize(Value, ObjectType, _options);
        WriteEncoded(stream, targetEncoding!, kind, xml);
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

        (Encoding? targetEncoding, CharsetKind kind) = XmlHttpHelpers.ResolveCharset(Headers.ContentType?.CharSet);
        if (kind == CharsetKind.Utf8)
        {
            if (_context is not null)
            {
                await Serializer.SerializeAsync(stream, Value, ObjectType, _context, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Serializer.SerializeAsync(stream, Value, ObjectType, _options, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        string xml = _context is not null
            ? Serializer.Serialize(Value, ObjectType, _context)
            : Serializer.Serialize(Value, ObjectType, _options);
        await WriteEncodedAsync(stream, targetEncoding!, kind, xml, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteEncoded(Stream stream, Encoding encoding, CharsetKind kind, string xml)
    {
        if (kind is CharsetKind.Utf16Ambiguous or CharsetKind.Utf16Le or CharsetKind.Utf16Be)
        {
            ReadOnlySpan<byte> preamble = encoding.Preamble;
            if (!preamble.IsEmpty)
            {
                stream.Write(preamble);
            }
        }

        byte[] encoded = encoding.GetBytes(xml);
        stream.Write(encoded, 0, encoded.Length);
    }

    private static async Task WriteEncodedAsync(
        Stream stream,
        Encoding encoding,
        CharsetKind kind,
        string xml,
        CancellationToken cancellationToken)
    {
        if (kind is CharsetKind.Utf16Ambiguous or CharsetKind.Utf16Le or CharsetKind.Utf16Be)
        {
            byte[] preamble = encoding.GetPreamble();
            if (preamble.Length > 0)
            {
                await stream.WriteAsync(preamble, cancellationToken).ConfigureAwait(false);
            }
        }

        byte[] encoded = encoding.GetBytes(xml);
        await stream.WriteAsync(encoded, cancellationToken).ConfigureAwait(false);
    }

    private static MediaTypeHeaderValue CloneMediaType(MediaTypeHeaderValue mediaType)
    {
        var clone = new MediaTypeHeaderValue(mediaType.MediaType!);
        foreach (NameValueHeaderValue param in mediaType.Parameters)
        {
            clone.Parameters.Add(new NameValueHeaderValue(param.Name, param.Value));
        }

        return clone;
    }
}
