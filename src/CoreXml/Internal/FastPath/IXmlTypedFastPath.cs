using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Serialization;

namespace CoreXml.Internal;

/// <summary>
/// Source-generator fast-path contract implemented by generated <see cref="XmlSerializerContext"/> types for
/// value-type roots so generic <see cref="XmlSerializer"/> entry points serialize and deserialize without boxing.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IXmlTypedFastPath<T>
{
    bool SupportsFastDeserialize { get; }
    bool TrySerialize(in T value, out byte[]? bytes);
    bool TrySerialize(in T value, IBufferWriter<byte> destination);
    bool TrySerialize(in T value, Stream destination);
    bool TrySerializeToString(in T value, out string? xml);
    bool TrySerialize(in T value, CoreXmlWriter writer);
    bool TryDeserialize(ReadOnlySpan<byte> xml, out T? value);
    bool TryDeserialize(CoreXmlReader reader, out T? value);
}

internal static class XmlTypedFastPathDispatch
{
    internal static bool TryDeserializeFast<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        ReadOnlySpan<byte> xml,
        out T? value)
    {
        XmlSerializerOptions options = context.Options;
        if (XmlInputRouteClassifier.ClassifyUtf8ByteHeader(xml, options) != XmlByteRouteKind.FastUtf8Eligible ||
            (options.PreservesReferences && !ReflectionFastCommon.IsPreserveDataContractIsReference(options)) ||
            options.XopResolver is not null ||
            (options.TypeDiscriminatorAttribute is not null && xml.IndexOf(":nil"u8) >= 0))
        {
            value = default;
            return false;
        }
        return typed.TryDeserialize(xml, out value);
    }

    internal static bool TryDeserializeCoreReader<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        CoreXmlReader reader,
        out T? value)
    {
        value = default;
        XmlSerializerOptions options = context.Options;
        if (options.PreservesReferences || options.XopResolver is not null || reader.XopResolver is not null)
            return false;
        if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
            return false;

        bool checkTrailing = reader.NodeType == CoreXmlNodeType.None || reader.Depth == 0;
        if (reader.MoveToContent() != CoreXmlNodeType.Element)
            return false;

        if (!typed.TryDeserialize(reader, out value))
            return false;

        if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
            CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
        if (checkTrailing && reader.MoveToContent() != CoreXmlNodeType.None)
            CoreXmlFastHelper.ThrowError(reader, "Content after the root element.");
        return true;
    }

    internal static bool TryDeserializeChars<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        ReadOnlySpan<char> xml,
        out T? value)
    {
        if (!typed.SupportsFastDeserialize)
        {
            value = default;
            return false;
        }
        // Decoded text must not silently strip a leading U+FEFF (which UTF-8 encoding would turn into a UTF-8 BOM).
        if (xml.Length > 4 * 1024 * 1024 || !XmlInputRouteClassifier.IsFastCharHeaderEligible(xml, context.Options))
        {
            value = default;
            return false;
        }
        if (xml.Length <= 680)
            return TryDeserializeShortChars(context, typed, xml, out value);
        int maxBytes = xml.Length <= 65536
            ? Encoding.UTF8.GetMaxByteCount(xml.Length)
            : Encoding.UTF8.GetByteCount(xml);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
                TryDeserializeFast(context, typed, rented.AsSpan(0, written), out value))
                return true;
            value = default;
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static bool TryDeserializeStream<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        Stream xml,
        out T? value)
    {
        if (!typed.SupportsFastDeserialize)
        {
            value = default;
            return false;
        }
        _ = context.Options;
        if (!xml.CanRead)
        {
            value = default;
            return false;
        }
        if (xml.GetType() == typeof(MemoryStream) && ((MemoryStream)xml).TryGetBuffer(out ArraySegment<byte> seg))
        {
            var ms = (MemoryStream)xml;
            long pos = ms.Position;
            long rem = ms.Length - pos;
            if (rem is > 0 and <= int.MaxValue &&
                TryDeserializeFast(context, typed, seg.AsSpan((int)pos, (int)rem), out value))
            {
                ms.Position = ms.Length;
                return true;
            }
            value = default;
            return false;
        }
        if (xml.CanSeek)
        {
            long startPos = xml.Position;
            long remaining = xml.Length - startPos;
            if (remaining is > 0 and <= 4 * 1024 * 1024)
            {
                int len = (int)remaining;
                if (len <= 2048)
                    return TryDeserializeShortStream(context, typed, xml, startPos, len, out value);
                byte[] rented = ArrayPool<byte>.Shared.Rent(len);
                try
                {
                    int read = xml.ReadAtLeast(rented.AsSpan(0, len), len, throwOnEndOfStream: false);
                    if (read == len && TryDeserializeFast(context, typed, rented.AsSpan(0, len), out value))
                        return true;
                    xml.Position = startPos;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }
        }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeShortChars<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        ReadOnlySpan<char> xml,
        out T? value)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan();
        if (Utf8.FromUtf16(xml, stackBuf, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
            TryDeserializeFast(context, typed, stackBuf[..written], out value))
            return true;
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeShortStream<T>(
        XmlSerializerContext context,
        IXmlTypedFastPath<T> typed,
        Stream xml,
        long startPos,
        int len,
        out T? value)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        int read = xml.ReadAtLeast(stackBuf, len, throwOnEndOfStream: false);
        if (read == len && TryDeserializeFast(context, typed, stackBuf, out value))
            return true;
        xml.Position = startPos;
        value = default;
        return false;
    }
}
