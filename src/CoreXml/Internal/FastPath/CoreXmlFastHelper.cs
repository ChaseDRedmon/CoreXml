using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using CoreXml.Internal.Reader;

namespace CoreXml.Internal;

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
        if (reader is RootOverrideFastPath.RootOverrideCoreXmlReader { RejectsNilXsiType: true } &&
            reader.HasAttributes &&
            reader.GetAttribute("type", XsiNamespace) is not null)
        {
            ThrowError(reader, "A nil element cannot carry a discriminator.");
        }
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
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    ThrowError(reader, "A nil element must not contain child elements.");
                    break;
                case CoreXmlNodeType.CDATA:
                    ThrowError(reader, "A nil element must not contain CDATA sections.");
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    if (!IsXmlWhitespaceOrEmpty(reader.Value))
                        ThrowError(reader, "A nil element must be empty.");
                    break;
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    break;
                default:
                    ThrowError(reader, "Unexpected node in a nil element.");
                    break;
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
            return Base64Accumulator.ReadElement(reader);
        }
        return Scalar.Parse(reader.ReadElementContentAsString(), targetType);
    }

    public static byte[] ReadElementBase64(CoreXmlReader reader)
    {
        ValidateScalarAttributes(reader);
        if (reader.CanReadBinaryContent)
        {
            return Base64Accumulator.ReadElement(reader);
        }
        return Convert.FromBase64String(reader.ReadElementContentAsString());
    }

    /// <summary>Skips the current element subtree while enforcing <paramref name="maxDepth"/> from <paramref name="elementDepth"/>.</summary>
    public static void SkipBounded(CoreXmlReader reader, int elementDepth, int maxDepth) =>
        XmlSerializer.SkipBounded(reader, elementDepth, maxDepth);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ResolveDefaultTextSkipMaxDepth(CoreXmlReader reader) =>
        reader.Settings is { MaxDepth: > 0 } settings ? settings.MaxDepth : 64;

    /// <summary>Reads the text body of an element with <c>[XmlText] byte[]</c> (attributes already inspected; positioned on element start).</summary>
    public static byte[] ReadTextElementBase64(CoreXmlReader reader) =>
        ReadTextElementBase64(reader, Math.Max(0, reader.Depth), ResolveDefaultTextSkipMaxDepth(reader));

    /// <summary>Reads the text body of an element with <c>[XmlText] byte[]</c> while enforcing <paramref name="maxDepth"/> on any skipped child elements.</summary>
    public static byte[] ReadTextElementBase64(CoreXmlReader reader, int elementDepth, int maxDepth)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return [];

        if (reader.CanReadBinaryContent)
        {
            Base64Accumulator buffer = default;
            try
            {
                while (reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                        ThrowError(reader, "Unexpected end of XML.");
                    if (reader.NodeType == CoreXmlNodeType.Element)
                    {
                        XmlSerializer.SkipBounded(reader, elementDepth + 1, maxDepth);
                        continue;
                    }
                    if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                    {
                        buffer.ReadContent(reader);
                        continue;
                    }
                    if (!reader.Read())
                        ThrowError(reader, "Unexpected end of XML.");
                }
                reader.ReadEndElement();
                return buffer.ToArray();
            }
            finally
            {
                buffer.Dispose();
            }
        }

        string text = ReadTextElementBodyString(reader, elementDepth, maxDepth);
        return Convert.FromBase64String(text);
    }

    /// <summary>Reads the text body of an element with <c>[XmlText]</c> (attributes already inspected; positioned on element start).</summary>
    public static string ReadTextElementString(CoreXmlReader reader) =>
        ReadTextElementString(reader, Math.Max(0, reader.Depth), ResolveDefaultTextSkipMaxDepth(reader));

    /// <summary>Reads the text body of an element with <c>[XmlText]</c> while enforcing <paramref name="maxDepth"/> on any skipped child elements.</summary>
    public static string ReadTextElementString(CoreXmlReader reader, int elementDepth, int maxDepth)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return string.Empty;
        return ReadTextElementBodyString(reader, elementDepth, maxDepth);
    }

    private static string ReadTextElementBodyString(CoreXmlReader reader, int elementDepth, int maxDepth)
    {
        string? first = null;
        StringBuilder? sb = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                XmlSerializer.SkipBounded(reader, elementDepth + 1, maxDepth);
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
    public static bool IsXmlWhitespaceOrEmpty(string text) =>
        text.Length == 0 || XmlCharacterScan.IndexOfNonSpace(text) < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string? LookupNamespace(CoreXmlReader reader, ReadOnlySpan<char> prefix) =>
        reader.LookupNamespace(prefix);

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
            $"Null cannot represent '{type}'.",
            null,
            reader.LineNumber,
            reader.LinePosition,
            reader.BaseURI);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowDuplicateMember(CoreXmlReader reader) =>
        throw new XmlProcessingException(
            $"Duplicate member '{reader.Name}'.",
            null,
            reader.LineNumber,
            reader.LinePosition,
            reader.BaseURI);
}
