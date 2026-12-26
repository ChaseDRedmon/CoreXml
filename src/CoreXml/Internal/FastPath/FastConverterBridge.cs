using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;

namespace CoreXml.Internal;

/// <summary>
/// Shared fast-path delegation helpers for leaf <see cref="XmlConverter"/> element properties,
/// enabling both reflection fast paths and source-generated fast paths to delegate a single leaf
/// element to its converter while keeping all sibling properties on direct UTF-8 reads and writes.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastConverterBridge
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    /// <summary>
    /// Writes a single leaf element delegated to <paramref name="converter"/> directly into <paramref name="sb"/>,
    /// honoring <see cref="XmlSerializerOptions.MaxDepth"/>, <c>xsi:nil</c>, and inherited/hoisted namespace context.
    /// </summary>
    public static void WriteLeafWithConverter(
        ref FastUtf8Buffer sb,
        XmlConverter converter,
        object? value,
        Type memberType,
        string localName,
        string namespaceUri,
        string parentDefaultNamespace,
        int depth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(memberType);
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(parentDefaultNamespace);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.IsReadOnly)
            options.MakeReadOnly();

        if (depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        Type actualType = Nullable.GetUnderlyingType(memberType) ?? memberType;
        if (value is null)
        {
            if (memberType.IsValueType && actualType == memberType)
                ThrowHelper.ThrowNullCannotRepresentInvalidOp(memberType);
        }
        else if (!actualType.IsInstanceOfType(value))
        {
            ThrowHelper.ThrowValueNotAssignable(memberType, nameof(value));
        }

        using var pooled = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using var writer = CoreUtf8XmlWriter.Create(pooled, options);

        int wrapperCount = Math.Max(0, depth);
        if (wrapperCount > 0)
        {
            XmlSerializerNamespaces? frozenNs = options.FrozenNamespaces;
            if (wrapperCount == 1)
            {
                writer.WriteStartElement(string.Empty, "_", parentDefaultNamespace);
                WriteHoistedPrefixBindings(writer, frozenNs);
            }
            else
            {
                writer.WriteStartElement(string.Empty, "_", string.Empty);
                WriteHoistedPrefixBindings(writer, frozenNs);
                for (int level = 1; level < wrapperCount - 1; level++)
                    writer.WriteStartElement(string.Empty, "_", string.Empty);
                writer.WriteStartElement(string.Empty, "_", parentDefaultNamespace);
            }
            // Flush the innermost wrapper start tag so pooled.WrittenCount marks the exact start of the leaf element.
            writer.WriteString(string.Empty);
        }

        int leafStart = pooled.WrittenCount;
        int leafDepth = wrapperCount + 1;
        writer.WriteStartElement(null, localName, namespaceUri);
        if (value is null)
        {
            writer.WriteAttributeString("xsi", "nil", XsiNamespace, "true");
        }
        else
        {
            writer.MinElementDepth = leafDepth;
            try
            {
                XmlSerializer.WriteWithConverterContext(converter, writer, value, options, depth);
            }
            finally
            {
                writer.MinElementDepth = 0;
            }
            if (writer.WriteState is not (CoreXmlWriteState.Element or CoreXmlWriteState.Content) || writer.Depth != leafDepth)
                ThrowHelper.ThrowInvalidOperationException("Converter left unbalanced XML elements or an open attribute.");
        }
        writer.WriteEndElement();
        int leafEnd = pooled.WrittenCount;

        if (leafEnd > leafStart)
            sb.Write(pooled.WrittenSpan.Slice(leafStart, leafEnd - leafStart));
    }

    /// <summary>
    /// Evaluates member omission, default-value comparison, nullable-annotation validation, indentation, and
    /// <see cref="WriteLeafWithConverter"/> for a single leaf element property.
    /// Returns <see langword="true"/> when an element was written to <paramref name="sb"/>, or <see langword="false"/> if omitted.
    /// </summary>
    public static bool TryWriteLeafWithConverter(
        ref FastUtf8Buffer sb,
        XmlConverter converter,
        object? value,
        Type memberType,
        string localName,
        string namespaceUri,
        string parentDefaultNamespace,
        int depth,
        XmlSerializerOptions options,
        XmlIgnoreCondition? memberIgnoreCondition = null,
        bool isRequired = false,
        bool isGetNullable = true,
        bool hasDefaultValue = false,
        object? defaultValue = null,
        Func<object, bool>? defaultValueTest = null,
        bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(memberType);
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(parentDefaultNamespace);
        ArgumentNullException.ThrowIfNull(options);

        XmlIgnoreCondition condition = memberIgnoreCondition ?? options.DefaultIgnoreCondition;
        if (!isRequired && condition == XmlIgnoreCondition.WhenWriting)
            return false;

        bool canBeNull = !memberType.IsValueType || Nullable.GetUnderlyingType(memberType) is not null;
        if (!isRequired && condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
        {
            if (condition == XmlIgnoreCondition.WhenWritingDefault && hasDefaultValue)
            {
                if (value is null)
                {
                    if (defaultValue is null) return false;
                }
                else if (defaultValueTest is not null ? defaultValueTest(value) : Equals(defaultValue, value))
                {
                    return false;
                }
            }
            else
            {
                if (value is null && canBeNull) return false;
                if (value is not null && !canBeNull && condition == XmlIgnoreCondition.WhenWritingDefault)
                {
                    if (defaultValueTest is not null)
                    {
                        if (defaultValueTest(value)) return false;
                    }
                    else if (!Scalar.IsSupported(memberType))
                    {
                        if (!memberType.IsInstanceOfType(value))
                            ThrowHelper.ThrowValueNotAssignable(memberType);
                        if (converter.IsDefaultValue(value)) return false;
                    }
                    else if (Scalar.IsDefault(value, memberType))
                    {
                        return false;
                    }
                }
            }
        }

        if (value is null && options.RespectNullableAnnotations && !isGetNullable &&
            (isRequired || memberIgnoreCondition is not null || !options.IgnoreNullValues))
        {
            ThrowHelper.ThrowXmlProcessingException($"Member '{localName}' does not allow a null getter result.");
        }

        if (value is null && !isRequired && memberIgnoreCondition is null && options.IgnoreNullValues)
            return false;

        if (indented)
            AppendLayout(ref sb, options, depth);

        WriteLeafWithConverter(ref sb, converter, value, memberType, localName, namespaceUri, parentDefaultNamespace, depth, options);
        return true;
    }

    /// <summary>
    /// Invokes a typed leaf <see cref="XmlConverter{T}"/> directly on a caller-owned <see cref="CoreXmlWriter"/>,
    /// enforcing <see cref="XmlSerializerOptions.MaxDepth"/>, converter write context depth, minimum element depth,
    /// and balanced element/attribute write state.
    /// </summary>
    public static void WriteCoreLeafWithConverter<T>(
        CoreXmlWriter writer,
        XmlConverter<T> converter,
        T value,
        int depth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        WriteCoreLeafWithConverterCore(writer, converter, value, depth, options);
    }

    /// <summary>
    /// Invokes a leaf <see cref="XmlConverter"/> (such as one produced by an <see cref="XmlConverterFactory"/>)
    /// directly on a caller-owned <see cref="CoreXmlWriter"/>, enforcing <see cref="XmlSerializerOptions.MaxDepth"/>,
    /// converter write context depth, minimum element depth, and balanced element/attribute write state.
    /// </summary>
    public static void WriteCoreLeafWithConverter(
        CoreXmlWriter writer,
        XmlConverter converter,
        object value,
        int depth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        WriteCoreLeafWithConverterCore(writer, converter, value, depth, options);
    }

    private static void WriteCoreLeafWithConverterCore(
        CoreXmlWriter writer,
        XmlConverter converter,
        object value,
        int depth,
        XmlSerializerOptions options)
    {
        if (!options.IsReadOnly)
            options.MakeReadOnly();

        int prevDepth = XmlSerializer.GetCurrentConverterWriteDepth();
        int effectiveDepth = prevDepth > 0 ? prevDepth + 1 + depth : depth;
        if (effectiveDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        if (writer is CoreUtf8XmlWriter utf8Writer)
        {
            int leafDepth = utf8Writer.Depth;
            int prevMin = utf8Writer.MinElementDepth;
            utf8Writer.MinElementDepth = leafDepth;
            try
            {
                XmlSerializer.WriteWithConverterContext(converter, writer, value, options, effectiveDepth);
            }
            finally
            {
                utf8Writer.MinElementDepth = prevMin;
            }
            if (writer.WriteState is not (CoreXmlWriteState.Element or CoreXmlWriteState.Content) || utf8Writer.Depth != leafDepth)
                ThrowHelper.ThrowInvalidOperationException("Converter left unbalanced XML elements or an open attribute.");
        }
        else
        {
            XmlSerializer.WriteWithConverterContext(converter, writer, value, options, effectiveDepth);
            if (writer.WriteState is not (CoreXmlWriteState.Element or CoreXmlWriteState.Content))
                ThrowHelper.ThrowInvalidOperationException("Converter left unbalanced XML elements or an open attribute.");
        }
    }

    /// <summary>
    /// Reads a single leaf element from a caller-owned <see cref="CoreXmlReader"/> using a typed
    /// <see cref="XmlConverter{T}"/>, enforcing <see cref="XmlSerializerOptions.MaxDepth"/> via a bounded
    /// <see cref="CoreXmlSubtreeReader"/> and validating reader failure/closed state and complete element consumption.
    /// </summary>
    public static T? ReadCoreLeafWithConverter<T>(
        CoreXmlReader reader,
        XmlConverter<T> converter,
        int currentDepth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(options);

        ValidateCoreReaderDepthAndState(reader, currentDepth, options, out int remainingDepth);
        T? result;
        using (var subtree = new CoreXmlSubtreeReader(reader, remainingDepth))
        {
            subtree.Read();
            result = converter.Read(subtree, options);
            ValidateCoreReaderState(reader);
            if (!subtree.EOF)
                CoreXmlFastHelper.ThrowError(subtree, "Converter must consume exactly one complete element.");
        }
        ValidateCoreReaderState(reader);
        reader.Read();
        ValidateCoreReaderState(reader);
        return result;
    }

    /// <summary>
    /// Reads a single leaf element from a caller-owned <see cref="CoreXmlReader"/> using a non-generic
    /// <see cref="XmlConverter"/> (such as one produced by an <see cref="XmlConverterFactory"/>),
    /// enforcing <see cref="XmlSerializerOptions.MaxDepth"/> via a bounded <see cref="CoreXmlSubtreeReader"/>
    /// and validating reader failure/closed state and complete element consumption.
    /// </summary>
    public static object? ReadCoreLeafWithConverter(
        CoreXmlReader reader,
        XmlConverter converter,
        int currentDepth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(options);

        ValidateCoreReaderDepthAndState(reader, currentDepth, options, out int remainingDepth);
        object? result;
        using (var subtree = new CoreXmlSubtreeReader(reader, remainingDepth))
        {
            subtree.Read();
            result = converter.ReadCore(subtree, options);
            ValidateCoreReaderState(reader);
            if (!subtree.EOF)
                CoreXmlFastHelper.ThrowError(subtree, "Converter must consume exactly one complete element.");
        }
        ValidateCoreReaderState(reader);
        reader.Read();
        ValidateCoreReaderState(reader);
        return result;
    }

    private static void ValidateCoreReaderDepthAndState(CoreXmlReader reader, int currentDepth, XmlSerializerOptions options, out int remainingDepth)
    {
        if (!options.IsReadOnly)
            options.MakeReadOnly();
        ValidateCoreReaderState(reader);
        if (currentDepth >= options.MaxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, options.MaxDepth);
        remainingDepth = options.MaxDepth - currentDepth;
        if (remainingDepth <= 0)
            XmlSerializer.ThrowDepthExceeded(reader, options.MaxDepth);
    }

    private static void ValidateCoreReaderState(CoreXmlReader reader)
    {
        XmlSerializer.ThrowIfReaderFailed(reader);
        if (reader.ReadState == CoreXmlReadState.Error)
            CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
        if (reader.ReadState == CoreXmlReadState.Closed)
            ThrowHelper.ThrowInvalidOperationException("The XML reader is closed.");
    }

    /// <summary>
    /// Reads a single captured leaf XML element slice via <paramref name="converter"/> using a bounded
    /// <see cref="XmlByteReader"/> and <see cref="CoreXmlSubtreeReader"/> preserving inherited ancestor namespaces
    /// and remaining <see cref="XmlSerializerOptions.MaxDepth"/>.
    /// </summary>
    public static object? ReadLeafWithConverter(
        XmlConverter converter,
        Type propertyType,
        ReadOnlySpan<byte> elementUtf8,
        KeyValuePair<string, string>[]? ancestorNamespaces,
        int remainingMaxDepth,
        XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(propertyType);
        ArgumentNullException.ThrowIfNull(options);

        if (remainingMaxDepth <= 0)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        bool wrapped = ancestorNamespaces is { Length: > 0 };
        byte[]? rented = null;
        int totalLen;
        int readerMaxDepth;
        try
        {
            if (!wrapped)
            {
                totalLen = elementUtf8.Length;
                rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, totalLen));
                elementUtf8.CopyTo(rented);
                readerMaxDepth = Math.Clamp(remainingMaxDepth, 1, 1024);
            }
            else
            {
                StackBuffer512<byte> initStorage = default;
                var buf = new FastUtf8Buffer(initStorage.AsSpan());
                try
                {
                    buf.Write("<_"u8);
                    for (int i = 0; i < ancestorNamespaces!.Length; i++)
                    {
                        KeyValuePair<string, string> binding = ancestorNamespaces[i];
                        if (binding.Key.Length == 0)
                        {
                            buf.Write(" xmlns=\""u8);
                        }
                        else
                        {
                            buf.Write(" xmlns:"u8);
                            WriteUtf8String(ref buf, binding.Key);
                            buf.Write("=\""u8);
                        }
                        if (binding.Value.Length != 0)
                            FastXmlEscape.WriteValidatedAttribute(ref buf, binding.Value);
                        buf.WriteByte((byte)'"');
                    }
                    buf.WriteByte((byte)'>');
                    buf.Write(elementUtf8);
                    buf.Write("</_>"u8);

                    ReadOnlySpan<byte> written = buf.WrittenSpan;
                    totalLen = written.Length;
                    rented = ArrayPool<byte>.Shared.Rent(totalLen);
                    written.CopyTo(rented);
                }
                finally
                {
                    buf.Dispose();
                }
                readerMaxDepth = Math.Clamp(remainingMaxDepth + 1, 1, 1024);
            }

            long documentLimit = options.MaxCharactersInDocument;
            if (wrapped && documentLimit > 0)
            {
                long wrapperOverhead = totalLen - elementUtf8.Length;
                documentLimit = wrapperOverhead > long.MaxValue - documentLimit
                    ? long.MaxValue
                    : documentLimit + wrapperOverhead;
            }

            using var byteReader = new XmlByteReader(
                rented,
                totalLen,
                documentLimit: documentLimit,
                maxDepth: readerMaxDepth,
                xmlEdition: options.XmlEdition,
                allowDtd: false,
                entityLimit: options.MaxCharactersFromEntities,
                normalizeParserFailures: true,
                validatedUtf8: false);

            if (byteReader.MoveToContent() != CoreXmlNodeType.Element)
                ThrowHelper.ThrowXmlProcessingException("Expected XML element for converter.");
            if (wrapped)
            {
                if (!byteReader.Read() || byteReader.MoveToContent() != CoreXmlNodeType.Element)
                    ThrowHelper.ThrowXmlProcessingException("Expected XML element for converter.");
            }

            object? result;
            using (var subtree = new CoreXmlSubtreeReader(byteReader, remainingMaxDepth))
            {
                subtree.Read();
                result = converter.ReadCore(subtree, options);
                byteReader.ThrowIfFailed();
                if (!subtree.EOF)
                    ThrowHelper.ThrowXmlProcessingException("Converter must consume exactly one complete element.");
            }
            byteReader.ThrowIfFailed();
            return result;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void WriteHoistedPrefixBindings(CoreUtf8XmlWriter writer, XmlSerializerNamespaces? frozenNs)
    {
        if (frozenNs is not { Count: > 0 })
            return;

        ReadOnlySpan<KeyValuePair<string, string>> entries = frozenNs.AsSpan();
        HashSet<string>? seen = null;
        for (int i = 0; i < entries.Length; i++)
        {
            string pfx = entries[i].Key;
            string uri = entries[i].Value;
            if (pfx.Length == 0 || string.Equals(pfx, "xml", StringComparison.Ordinal) || string.Equals(pfx, "xmlns", StringComparison.Ordinal))
                continue;
            if (seen is null)
            {
                seen = new HashSet<string>(StringComparer.Ordinal) { pfx };
            }
            else if (!seen.Add(pfx))
            {
                continue;
            }
            writer.WriteAttributeString("xmlns", pfx, XmlnsNamespace, uri);
        }
    }

    private static void AppendLayout(ref FastUtf8Buffer sb, XmlSerializerOptions options, int depth)
    {
        if (options.IndentSize == 0 || depth == 0)
        {
            sb.WriteNewLine(options.NewLine);
            return;
        }
        sb.WriteNewLineAndIndent(options.NewLine, options.IndentCharacter, depth * options.IndentSize);
    }

    private static void WriteUtf8String(ref FastUtf8Buffer sb, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        Span<byte> dst = sb.GetSpan(byteCount);
        sb.Advance(Encoding.UTF8.GetBytes(text, dst));
    }
}
