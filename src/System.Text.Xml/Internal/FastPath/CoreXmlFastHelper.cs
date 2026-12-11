using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace System.Text.Xml.Internal;

/// <summary>
/// Shared zero-dependency fast-path helpers for direct <see cref="CoreXmlWriter"/> serialization and
/// <see cref="CoreXmlReader"/> deserialization used by both source-generated contexts and compiled
/// reflection fast paths.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CoreXmlFastHelper
{
    public const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    public const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    // ---- CoreXmlWriter helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteNilElement(CoreXmlWriter writer, string name, string ns)
    {
        writer.WriteStartElement(name, ns);
        writer.WriteAttributeString("xsi", "nil", XsiNamespace, "true");
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteStringElement(CoreXmlWriter writer, string name, string ns, string? value, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) WriteNilElement(writer, name, ns);
            return;
        }
        writer.WriteStartElement(name, ns);
        if (value.Length > 0)
        {
            FastWriteValidation.Validate(value);
            writer.WriteString(value);
        }
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteBase64Element(CoreXmlWriter writer, string name, string ns, byte[]? value, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) WriteNilElement(writer, name, ns);
            return;
        }
        writer.WriteStartElement(name, ns);
        if (value.Length > 0)
        {
            writer.WriteBase64(value, 0, value.Length);
        }
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteInt32Element(CoreXmlWriter writer, string name, string ns, int value)
    {
        writer.WriteStartElement(name, ns);
        writer.WriteValue(value);
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteInt64Element(CoreXmlWriter writer, string name, string ns, long value)
    {
        writer.WriteStartElement(name, ns);
        writer.WriteValue(value);
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteBooleanElement(CoreXmlWriter writer, string name, string ns, bool value)
    {
        writer.WriteStartElement(name, ns);
        writer.WriteValue(value);
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteDecimalElement(CoreXmlWriter writer, string name, string ns, decimal value)
    {
        writer.WriteStartElement(name, ns);
        writer.WriteValue(value);
        writer.WriteEndElement();
    }

    public static void WriteFormattedElement(CoreXmlWriter writer, string name, string ns, object value, Type actualType)
    {
        writer.WriteStartElement(name, ns);
        string text = Scalar.Format(value, actualType);
        if (text.Length > 0)
        {
            writer.WriteString(text);
        }
        writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteStringAttribute(CoreXmlWriter writer, string name, string value)
    {
        FastWriteValidation.Validate(value);
        writer.WriteAttributeString(null, name, string.Empty, value);
    }

    public static void WriteFormattedAttribute(CoreXmlWriter writer, string name, object value, Type actualType)
    {
        writer.WriteAttributeString(null, name, string.Empty, Scalar.Format(value, actualType));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteTextString(CoreXmlWriter writer, string value)
    {
        if (value.Length > 0)
        {
            FastWriteValidation.Validate(value);
        }
        // [XmlText] always commits text content (even "") so empty text renders <Elem></Elem>.
        writer.WriteString(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteTextBase64(CoreXmlWriter writer, byte[] value)
    {
        if (value.Length > 0)
        {
            writer.WriteBase64(value, 0, value.Length);
        }
        else
        {
            writer.WriteString(string.Empty);
        }
    }

    public static void WriteTextFormatted(CoreXmlWriter writer, object value, Type actualType)
    {
        writer.WriteString(Scalar.Format(value, actualType));
    }

    // ---- CoreXmlReader helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNilElement(CoreXmlReader reader)
    {
        if (!reader.HasAttributes) return false;
        string? nil = reader.GetAttribute("nil", XsiNamespace);
        return nil is not null && Scalar.ParseBoolean(nil);
    }

    /// <summary>Consumes a nil element (verifying no non-whitespace child content) and advances past it.</summary>
    public static void ConsumeNilElement(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader, allowNil: true);
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }
        reader.ReadStartElement();
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.CDATA)
                ThrowError(reader, "A nil element must be empty.");
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                if (!IsXmlWhitespaceOrEmpty(reader.Value))
                    ThrowError(reader, "A nil element must be empty.");
            }
            if (!reader.Read())
                ThrowError(reader, "Unexpected end of XML.");
        }
        reader.ReadEndElement();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ValidateScalarAttributes(CoreXmlReader reader, bool allowNil = true)
    {
        if (!reader.HasAttributes) return;
        ValidateScalarAttributesSlow(reader, allowNil);
    }

    private static void ValidateScalarAttributesSlow(CoreXmlReader reader, bool allowNil)
    {
        if (allowNil) return;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, XsiNamespace, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                {
                    ThrowError(reader, $"Unexpected attribute '{reader.Name}'.");
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ReadElementString(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        return reader.ReadElementContentAsString();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ReadElementInt32(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        try { return reader.ReadElementContentAsInt(); }
        catch (XmlProcessingException ex) when (ex.InnerException is FormatException or OverflowException) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ReadElementInt64(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        try { return reader.ReadElementContentAsLong(); }
        catch (XmlProcessingException ex) when (ex.InnerException is FormatException or OverflowException) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ReadElementBoolean(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        try { return reader.ReadElementContentAsBoolean(); }
        catch (XmlProcessingException ex) when (ex.InnerException is FormatException or OverflowException) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal ReadElementDecimal(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        try { return reader.ReadElementContentAsDecimal(); }
        catch (XmlProcessingException ex) when (ex.InnerException is FormatException or OverflowException) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    public static object ReadElementScalar(CoreXmlReader reader, Type targetType)
    {
        ValidateScalarAttributes(reader);
        if (targetType == typeof(byte[]) && reader.CanReadBinaryContent)
        {
            return ReadElementBase64Core(reader);
        }
        return Scalar.Parse(reader.ReadElementContentAsString(), targetType);
    }

    public static byte[] ReadElementBase64(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        if (reader.CanReadBinaryContent)
        {
            return ReadElementBase64Core(reader);
        }
        return Convert.FromBase64String(reader.ReadElementContentAsString());
    }

    private static byte[] ReadElementBase64Core(CoreXmlReader reader)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
        int total = 0;
        try
        {
            while (true)
            {
                if (buffer.Length - total < 4096)
                {
                    byte[] grown = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                    buffer.AsSpan(0, total).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }
                int read = reader.ReadElementContentAsBase64(buffer, total, buffer.Length - total);
                if (read == 0) break;
                total += read;
            }
            if (total == 0) return [];
            byte[] result = new byte[total];
            buffer.AsSpan(0, total).CopyTo(result);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads the text body of an element with <c>[XmlText] byte[]</c> (attributes already inspected; positioned on element start).</summary>
    public static byte[] ReadTextElementBase64(CoreXmlReader reader)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return [];

        if (reader.CanReadBinaryContent)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
            int total = 0;
            try
            {
                while (reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                        ThrowError(reader, "Unexpected end of XML.");
                    if (reader.NodeType == CoreXmlNodeType.Element)
                    {
                        reader.Skip();
                        continue;
                    }
                    if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                    {
                        while (true)
                        {
                            if (buffer.Length - total < 4096)
                            {
                                byte[] grown = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                                buffer.AsSpan(0, total).CopyTo(grown);
                                ArrayPool<byte>.Shared.Return(buffer);
                                buffer = grown;
                            }
                            int read = reader.ReadContentAsBase64(buffer, total, buffer.Length - total);
                            if (read == 0) break;
                            total += read;
                        }
                        continue;
                    }
                    if (!reader.Read())
                        ThrowError(reader, "Unexpected end of XML.");
                }
                reader.ReadEndElement();
                if (total == 0) return [];
                byte[] result = new byte[total];
                buffer.AsSpan(0, total).CopyTo(result);
                return result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        string text = ReadTextElementBodyString(reader);
        return Convert.FromBase64String(text);
    }

    /// <summary>Reads the text body of an element with <c>[XmlText]</c> (attributes already inspected; positioned on element start).</summary>
    public static string ReadTextElementString(CoreXmlReader reader)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return string.Empty;
        return ReadTextElementBodyString(reader);
    }

    private static string ReadTextElementBodyString(CoreXmlReader reader)
    {
        string? first = null;
        StringBuilder? sb = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                reader.Skip();
                continue;
            }
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string part = reader.Value;
                if (first is null) first = part;
                else (sb ??= new StringBuilder(first)).Append(part);
            }
            if (!reader.Read())
                ThrowError(reader, "Unexpected end of XML.");
        }
        reader.ReadEndElement();
        return sb is not null ? sb.ToString() : (first ?? string.Empty);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static object ParseScalar(string text, Type targetType) => Scalar.Parse(text, targetType);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsXmlWhitespaceOrEmpty(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not (' ' or '\t' or '\r' or '\n')) return false;
        }
        return true;
    }

    public static XmlProcessingException Error(CoreXmlReader reader, string message) =>
        new(message, null, reader.LineNumber, reader.LinePosition, reader.BaseURI);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowError(CoreXmlReader reader, string message) =>
        throw new XmlProcessingException(message, null, reader.LineNumber, reader.LinePosition, reader.BaseURI);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowNullCannotRepresent(CoreXmlReader reader, Type type) =>
        throw new XmlProcessingException(
            string.Create(CultureInfo.InvariantCulture, $"Null cannot represent '{type}'."),
            null,
            reader.LineNumber,
            reader.LinePosition,
            reader.BaseURI);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowDuplicateMember(CoreXmlReader reader) =>
        throw new XmlProcessingException(
            string.Create(CultureInfo.InvariantCulture, $"Duplicate member '{reader.Name}'."),
            null,
            reader.LineNumber,
            reader.LinePosition,
            reader.BaseURI);
}
