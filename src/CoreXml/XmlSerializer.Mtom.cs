using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using CoreXml.Internal.Reader;
using CoreXml.Mtom;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const int StreamBase64ChunkBytes = 48 * 1024; // Exact multiple of 3 for padding-free streaming Base64.

    internal static bool IsBinaryOrStreamType(Type type)
    {
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        return actual == typeof(byte[]) ||
               actual == typeof(Memory<byte>) ||
               actual == typeof(ReadOnlyMemory<byte>) ||
               actual == typeof(Stream);
    }

    internal static XmlXopResolver? ResolveXopWriter(CoreXmlWriter writer, XmlSerializerOptions options, out int thresholdBytes)
    {
        if (options.XopResolver is { } optResolver)
        {
            thresholdBytes = options.MtomThresholdBytes;
            return optResolver;
        }
        if (writer.XopResolver is { } writerResolver)
        {
            thresholdBytes = writer.MtomThresholdBytes;
            return writerResolver;
        }
        thresholdBytes = XmlXopLimits.DefaultMtomThresholdBytes;
        return null;
    }

    internal static XmlXopResolver? ResolveXopReader(CoreXmlReader reader, XmlSerializerOptions options) =>
        options.XopResolver ?? reader.XopResolver;

    internal static bool TryWriteXopBinary(CoreXmlWriter writer, ReadOnlyMemory<byte> data, XmlSerializerOptions options)
    {
        XmlXopResolver? resolver = ResolveXopWriter(writer, options, out int threshold);
        if (resolver is null || data.Length < threshold)
            return false;

        string contentId = resolver.RegisterAttachment(data);
        WriteXopIncludeElement(writer, contentId);
        return true;
    }

    internal static void WriteStreamElementContent(CoreXmlWriter writer, Stream stream, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        XmlXopResolver? resolver = ResolveXopWriter(writer, options, out _);
        if (resolver is not null)
        {
            string contentId = resolver.RegisterAttachment(stream);
            WriteXopIncludeElement(writer, contentId);
            return;
        }

        writer.WriteBase64Stream(stream);
    }

    internal static void WriteXopIncludeElement(CoreXmlWriter writer, string normalizedContentId)
    {
        string href = XmlXopCid.FormatCidHref(normalizedContentId);
        writer.WriteStartElement(XmlXopConstants.XopPrefix, XmlXopConstants.IncludeLocalName, XmlXopConstants.XopNamespace);
        writer.WriteAttributeString(XmlXopConstants.HrefLocalName, href);
        writer.WriteEndElement();
    }

    internal static bool IsXopIncludeElement(CoreXmlReader reader) =>
        reader.NodeType == CoreXmlNodeType.Element &&
        string.Equals(reader.LocalName, XmlXopConstants.IncludeLocalName, StringComparison.Ordinal) &&
        string.Equals(reader.NamespaceURI, XmlXopConstants.XopNamespace, StringComparison.Ordinal);

    /// <summary>
    /// Reads a binary (<c>byte[]</c>, <c>Memory&lt;byte&gt;</c>, <c>ReadOnlyMemory&lt;byte&gt;</c>) or
    /// <see cref="Stream"/> element that may contain either inline Base64 text or a W3C XOP
    /// <c>&lt;xop:Include href="cid:..."/&gt;</c> child element.
    /// </summary>
    internal static object ReadBinaryOrStreamElement(CoreXmlReader reader, Type actualType, XmlSerializerOptions options)
    {
        XmlXopResolver? xop = ResolveXopReader(reader, options);
        if (actualType != typeof(Stream) && xop is null && reader.CanReadBinaryContent)
        {
            // Fast path when MTOM/XOP is not active: check for unexpected <xop:Include> or decode Base64 directly.
            byte[] fastDecoded = Base64Accumulator.ReadElement(reader);
            ThrowIfReaderFailed(reader);
            return WrapBinaryResult(fastDecoded, actualType);
        }

        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
            return actualType == typeof(Stream)
                ? new MemoryStream([], writable: false)
                : WrapBinaryResult([], actualType);
        }

        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);

        object? xopResult = null;
        Base64Accumulator acc = default;
        StringBuilder? fallbackBase64Text = null;
        bool sawNonWhitespaceText = false;
        try
        {
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                ThrowIfReaderFailed(reader);
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    ThrowError(reader, "Unexpected end of XML while reading binary element.");

                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    if (IsXopIncludeElement(reader))
                    {
                        if (xopResult is not null)
                            ThrowError(reader, "A binary element may contain at most one <xop:Include> element.");
                        if (sawNonWhitespaceText)
                            ThrowError(reader, "A binary element cannot mix inline Base64 text with <xop:Include>.");
                        xopResult = ReadXopIncludeElementValue(reader, actualType, options);
                        continue;
                    }
                    ThrowError(reader, $"Unexpected child element '{{{reader.NamespaceURI}}}{reader.LocalName}' inside binary element.");
                }
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA)
                {
                    if (xopResult is not null)
                    {
                        if (!IsXmlWhitespaceOrEmpty(reader.Value))
                            ThrowError(reader, "Unexpected text after <xop:Include> inside binary element.");
                        reader.Read();
                        ThrowIfReaderFailed(reader);
                        continue;
                    }
                    if (IsXmlWhitespaceOrEmpty(reader.Value))
                    {
                        reader.Read();
                        ThrowIfReaderFailed(reader);
                        continue;
                    }
                    sawNonWhitespaceText = true;
                    if (reader.CanReadBinaryContent)
                    {
                        acc.ReadContent(reader);
                        ThrowIfReaderFailed(reader);
                        continue;
                    }
                    fallbackBase64Text ??= new StringBuilder();
                    fallbackBase64Text.Append(reader.Value);
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                }
                else if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                }
                else
                {
                    ThrowError(reader, "Unexpected node inside binary element.");
                }
            }

            reader.ReadEndElement();
            ThrowIfReaderFailed(reader);

            if (xopResult is not null)
                return xopResult;

            byte[] decoded = fallbackBase64Text is not null
                ? Convert.FromBase64String(fallbackBase64Text.ToString())
                : acc.ToArray();
            return actualType == typeof(Stream)
                ? new MemoryStream(decoded, writable: false)
                : WrapBinaryResult(decoded, actualType);
        }
        finally
        {
            acc.Dispose();
        }
    }

    internal static object ReadXopIncludeElementValue(CoreXmlReader reader, Type actualType, XmlSerializerOptions options)
    {
        XmlXopResolver? xop = ResolveXopReader(reader, options);
        if (xop is null)
            ThrowError(reader, "Encountered <xop:Include> element but no XmlXopResolver is configured.");

        string? href = null;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal))
                    continue;
                if (reader.NamespaceURI.Length == 0 && string.Equals(reader.LocalName, XmlXopConstants.HrefLocalName, StringComparison.Ordinal))
                {
                    href = reader.Value;
                    continue;
                }
                ThrowError(reader, $"Unexpected attribute '{reader.Name}' on <xop:Include>.");
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        string contentId = XmlXopCid.ParseCidHref(href);

        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
        }
        else
        {
            reader.ReadStartElement();
            ThrowIfReaderFailed(reader);
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                    continue;
                }
                ThrowError(reader, "<xop:Include> element must be empty.");
            }
            reader.ReadEndElement();
            ThrowIfReaderFailed(reader);
        }

        if (actualType == typeof(Stream))
        {
            if (!xop.TryOpenAttachment(contentId, out Stream? attachmentStream))
                ThrowError(reader, $"XOP attachment '{contentId}' was not found.");
            return attachmentStream;
        }

        if (xop.TryReadAttachmentBytes(contentId, out ReadOnlyMemory<byte> directBytes))
        {
            byte[] copy = directBytes.ToArray();
            return WrapBinaryResult(copy, actualType);
        }

        if (!xop.TryOpenAttachment(contentId, out Stream? stream))
            ThrowError(reader, $"XOP attachment '{contentId}' was not found.");

        using (stream)
        {
            if (stream.CanSeek)
            {
                long remaining = stream.Length - stream.Position;
                if (remaining < 0) remaining = 0;
                if (remaining > Array.MaxLength)
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"XOP attachment '{contentId}' exceeds maximum single array length ({Array.MaxLength} bytes)."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                byte[] exact = remaining == 0 ? [] : new byte[(int)remaining];
                if (exact.Length > 0)
                {
                    try
                    {
                        stream.ReadExactly(exact);
                    }
                    catch
                    {
                        CryptographicOperations.ZeroMemory(exact);
                        throw;
                    }
                }
                return WrapBinaryResult(exact, actualType);
            }
            using var pooled = new XmlPooledBufferWriter(4096);
            using (Stream ws = pooled.AsWriteStream())
                stream.CopyTo(ws);
            return WrapBinaryResult(pooled.ToArray(), actualType);
        }
    }

    private static object WrapBinaryResult(byte[] bytes, Type actualType)
    {
        if (actualType == typeof(byte[])) return bytes;
        if (actualType == typeof(Memory<byte>)) return new Memory<byte>(bytes);
        return new ReadOnlyMemory<byte>(bytes);
    }

    internal static void WriteStreamAsBase64Chunks(CoreXmlWriter writer, Stream stream)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBase64ChunkBytes);
        try
        {
            int filled = 0;
            while (true)
            {
                int read = stream.Read(buffer, filled, StreamBase64ChunkBytes - filled);
                if (read == 0)
                {
                    if (filled > 0)
                        writer.WriteBase64(buffer, 0, filled);
                    break;
                }
                filled += read;
                int aligned = (filled / 3) * 3;
                if (aligned > 0)
                {
                    writer.WriteBase64(buffer, 0, aligned);
                    int rem = filled - aligned;
                    if (rem > 0)
                        buffer.AsSpan(aligned, rem).CopyTo(buffer);
                    filled = rem;
                }
            }
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }
    }
}
