using System.Buffers;
using System.Buffers.Text;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Hl7.Fhir.Introspection;
using Hl7.Fhir.Model;
using Hl7.Fhir.Specification;
using LinqExpression = System.Linq.Expressions.Expression;

namespace CoreXml.Interop.Tests.Fhir;

/// <summary>
/// Direct UTF-8 FHIR R4 XML serializer and deserializer for Firely SDK POCOs (<see cref="Hl7.Fhir.Model.Resource"/>),
/// built solely on <see cref="Utf8XmlReader"/>, <see cref="Utf8XmlWriter"/>, and Firely's <see cref="ModelInspector"/>
/// metadata — with zero <see cref="System.Xml.XmlReader"/> or <see cref="System.Xml.XmlWriter"/> usage.
/// </summary>
public static class CoreXmlFirelyXmlEngine
{
    private const string FhirNamespace = "http://hl7.org/fhir";
    private static readonly byte[] s_fhirNamespaceUtf8 = "http://hl7.org/fhir"u8.ToArray();
    private static readonly byte[] s_xmlnsUtf8 = "xmlns"u8.ToArray();
    private static readonly byte[] s_idUtf8 = "id"u8.ToArray();
    private static readonly byte[] s_urlUtf8 = "url"u8.ToArray();
    private static readonly byte[] s_valueUtf8 = "value"u8.ToArray();
    private static readonly byte[] s_trueUtf8 = "true"u8.ToArray();
    private static readonly byte[] s_falseUtf8 = "false"u8.ToArray();
    private static readonly byte[] s_xhtmlNsUtf8 = "http://www.w3.org/1999/xhtml"u8.ToArray();
    private static readonly byte[] s_divUtf8 = "div"u8.ToArray();
    private static readonly Encoding s_utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly ModelInspector s_inspector = ModelInfo.ModelInspector;
    private static readonly ConcurrentDictionary<Type, TypePlan> s_typePlans = new();
    private static readonly ConcurrentDictionary<string, TypePlan?> s_resourcePlans = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Type, string> s_fhirTypeNames = new();
    private static readonly ConcurrentDictionary<(PropPlan Prop, Type RuntimeType), byte[]> s_choiceNames = new();

    private static readonly XmlWriterOptions s_writerOptions = new()
    {
        NamespaceMode = true,
        LexicalMode = true,
        BufferedOutput = true,
        MaxDepth = 128,
        MaxDocumentBytes = 64L * 1024 * 1024,
        MaxAttributes = 256,
        MaxNameLength = 1024,
    };

    private static readonly XmlWriterOptions s_xhtmlWriterOptions = new()
    {
        NamespaceMode = true,
        LexicalMode = true,
        BufferedOutput = true,
        MaxDepth = 64,
        MaxDocumentBytes = 16L * 1024 * 1024,
        MaxAttributes = 256,
        MaxNameLength = 1024,
    };

    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        MaxDepth = 128,
        MaxAttributes = 256,
        MaxNameLength = 1024,
    };

    [ThreadStatic]
    private static Utf8XmlWriter? t_writer;
    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;
    [ThreadStatic]
    private static Utf8XmlWriter? t_xhtmlWriter;
    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_xhtmlBuffer;
    [ThreadStatic]
    private static byte[]? t_fmtBuf;
    private static readonly byte[] s_extensionUtf8 = "extension"u8.ToArray();

    /// <summary>Serializes a Firely <see cref="Resource"/> directly to UTF-8 FHIR+XML bytes.</summary>
    public static byte[] SerializeToUtf8Bytes(Resource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArrayBufferWriter<byte> buffer = t_buffer ??= new ArrayBufferWriter<byte>(2048);
        buffer.Clear();
        Serialize(resource, buffer);
        byte[] bytes = buffer.WrittenSpan.ToArray();
        if (buffer.Capacity > 1024 * 1024)
            t_buffer = null;
        return bytes;
    }

    /// <summary>Serializes a Firely <see cref="Resource"/> directly into <paramref name="destination"/>.</summary>
    public static void Serialize(Resource resource, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(destination);

        Utf8XmlWriter writer = t_writer ??= new Utf8XmlWriter(destination, s_writerOptions);
        writer.Reset(destination, s_writerOptions);
        TypePlan plan = GetTypePlan(resource.GetType());
        writer.StartElementUtf8(plan.NameUtf8);
        writer.AttributeUtf8(s_xmlnsUtf8, s_fhirNamespaceUtf8);
        WriteObjectBody(writer, resource, plan);
        writer.EndElement();
        writer.Flush();
    }

    /// <summary>Deserializes UTF-8 FHIR+XML bytes into a strongly-typed Firely <see cref="Resource"/>.</summary>
    public static T Deserialize<T>(ReadOnlySpan<byte> utf8Xml) where T : Resource
    {
        Resource resource = DeserializeResource(utf8Xml);
        if (resource is T typed)
            return typed;
        throw new InvalidDataException($"Expected FHIR resource '{typeof(T).Name}' but read '{resource.GetType().Name}'.");
    }

    /// <summary>Deserializes UTF-8 FHIR+XML bytes into a Firely <see cref="Resource"/>.</summary>
    public static Resource DeserializeResource(ReadOnlySpan<byte> utf8Xml)
    {
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(s_readerOptions));
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                string rootLocal = reader.GetLocalName();
                string rootPrefix = reader.GetPrefix();
                string? defaultNs = null;
                string? prefixNs = null;

                // Read attributes on the root element to verify FHIR XML namespace binding.
                var pendingAttrs = new List<(string Name, string Value)>(4);
                while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
                {
                    if (reader.NameEquals(s_xmlnsUtf8))
                    {
                        defaultNs = reader.GetString();
                    }
                    else if (reader.PrefixEquals(s_xmlnsUtf8))
                    {
                        string pfx = reader.GetLocalName();
                        string nsUri = reader.GetString();
                        if (string.Equals(pfx, rootPrefix, StringComparison.Ordinal))
                            prefixNs = nsUri;
                    }
                    else
                    {
                        pendingAttrs.Add((reader.GetLocalName(), reader.GetString()));
                    }
                }

                string effectiveNs = rootPrefix.Length == 0 ? (defaultNs ?? string.Empty) : (prefixNs ?? string.Empty);
                if (!string.Equals(effectiveNs, FhirNamespace, StringComparison.Ordinal))
                    throw new InvalidDataException($"Expected FHIR namespace '{FhirNamespace}', found '{effectiveNs}'.");

                TypePlan rootPlan = GetResourcePlan(rootLocal)
                    ?? throw new InvalidDataException($"Unknown FHIR R4 resource element '{rootLocal}'.");

                var instance = (Resource)rootPlan.Factory();
                // Apply any non-xmlns attributes (rare on resources).
                foreach ((string attrName, string attrVal) in pendingAttrs)
                    ApplyAttribute(instance, rootPlan, attrName, attrVal);

                // Continue reading the token already fetched after attributes (unless it was already EndElement).
                if (reader.TokenType == XmlTokenType.EndElement)
                    return instance;

                ReadObjectChildren(ref reader, instance, rootPlan, currentTokenReady: true, activeDefaultNs: defaultNs);
                return instance;
            }
            if (reader.TokenType is XmlTokenType.XmlDeclaration or XmlTokenType.Whitespace or XmlTokenType.Comment)
                continue;
            throw new InvalidDataException($"Unexpected token '{reader.TokenType}' before FHIR root element.");
        }

        throw new InvalidDataException("Empty FHIR XML document.");
    }

    private static void WriteObjectBody(Utf8XmlWriter writer, Base instance, TypePlan plan)
    {
        if (instance is PrimitiveType prim)
        {
            if (prim.ElementId is { } eid)
            {
                ReadOnlySpan<byte> eidUtf8 = EncodeTempUtf8(eid, out byte[]? idBuf, out _);
                try { writer.AttributeUtf8(s_idUtf8, eidUtf8); }
                finally { ReturnTemp(idBuf); }
            }
            WritePrimitiveJsonValueAttribute(writer, s_valueUtf8, prim);
            List<Extension>? exts = prim.Extension;
            if (exts is { Count: > 0 })
            {
                TypePlan extPlan = GetTypePlan(typeof(Extension));
                for (int i = 0; i < exts.Count; i++)
                {
                    Extension? ext = exts[i];
                    if (ext is null) continue;
                    writer.StartElementUtf8(s_extensionUtf8);
                    WriteObjectBody(writer, ext, extPlan);
                    writer.EndElement();
                }
            }
            return;
        }

        // 1. Attributes first (id, url, value, etc.).
        PropPlan[] attrs = plan.AttrProps;
        for (int i = 0; i < attrs.Length; i++)
        {
            PropPlan attr = attrs[i];
            object? val = attr.Getter(instance);
            if (val is null) continue;
            WriteAttributeValue(writer, attr, val);
        }

        // 2. Child elements in canonical FHIR PropertyMapping.Order sequence.
        PropPlan[] children = plan.ChildProps;
        for (int i = 0; i < children.Length; i++)
        {
            PropPlan prop = children[i];
            object? val = prop.Getter(instance);
            if (val is null) continue;

            if (prop.IsCollection)
            {
                if (val is IList list)
                {
                    int count = list.Count;
                    for (int j = 0; j < count; j++)
                    {
                        object? item = list[j];
                        if (item is not null)
                            WriteChildItem(writer, prop, item);
                    }
                }
                else if (val is IEnumerable enumerable)
                {
                    foreach (object? item in enumerable)
                    {
                        if (item is not null)
                            WriteChildItem(writer, prop, item);
                    }
                }
            }
            else
            {
                WriteChildItem(writer, prop, val);
            }
        }
    }

    private static void WriteAttributeValue(Utf8XmlWriter writer, PropPlan attr, object value)
    {
        if (value is string str)
        {
            writer.Attribute(attr.Name, str);
            return;
        }
        if (value is bool b)
        {
            writer.AttributeUtf8(attr.NameUtf8, b ? s_trueUtf8 : s_falseUtf8);
            return;
        }
        if (value is decimal d)
        {
            byte[] buf = t_fmtBuf ??= new byte[64];
            if (Utf8Formatter.TryFormat(d, buf, out int written))
                writer.AttributeUtf8(attr.NameUtf8, buf.AsSpan(0, written));
            else
                writer.Attribute(attr.Name, d.ToString(CultureInfo.InvariantCulture));
            return;
        }
        if (value is int iv)
        {
            byte[] buf = t_fmtBuf ??= new byte[64];
            Utf8Formatter.TryFormat(iv, buf, out int written);
            writer.AttributeUtf8(attr.NameUtf8, buf.AsSpan(0, written));
            return;
        }
        if (value is long lv)
        {
            byte[] buf = t_fmtBuf ??= new byte[64];
            Utf8Formatter.TryFormat(lv, buf, out int written);
            writer.AttributeUtf8(attr.NameUtf8, buf.AsSpan(0, written));
            return;
        }
        if (value is DateTimeOffset dto)
        {
            writer.Attribute(attr.Name, dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
            return;
        }
        if (value is byte[] bytes)
        {
            writer.Attribute(attr.Name, Convert.ToBase64String(bytes));
            return;
        }
        if (value is PrimitiveType prim)
        {
            WritePrimitiveJsonValueAttribute(writer, attr.NameUtf8, prim);
            return;
        }
        writer.Attribute(attr.Name, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
    }

    private static void WritePrimitiveJsonValueAttribute(Utf8XmlWriter writer, ReadOnlySpan<byte> attrNameUtf8, PrimitiveType prim)
    {
        object? jsonVal = prim.JsonValue;
        if (jsonVal is null) return;
        switch (jsonVal)
        {
            case string s:
                ReadOnlySpan<byte> utf8 = EncodeTempUtf8(s, out byte[]? rented, out _);
                try { writer.AttributeUtf8(attrNameUtf8, utf8); }
                finally { ReturnTemp(rented); }
                break;
            case bool b:
                writer.AttributeUtf8(attrNameUtf8, b ? s_trueUtf8 : s_falseUtf8);
                break;
            case decimal d:
            {
                byte[] buf = t_fmtBuf ??= new byte[64];
                if (Utf8Formatter.TryFormat(d, buf, out int written))
                    writer.AttributeUtf8(attrNameUtf8, buf.AsSpan(0, written));
                else
                    writer.Attribute(Encoding.UTF8.GetString(attrNameUtf8), d.ToString(CultureInfo.InvariantCulture));
                break;
            }
            case int i:
            {
                byte[] buf = t_fmtBuf ??= new byte[64];
                Utf8Formatter.TryFormat(i, buf, out int written);
                writer.AttributeUtf8(attrNameUtf8, buf.AsSpan(0, written));
                break;
            }
            case long l:
            {
                byte[] buf = t_fmtBuf ??= new byte[64];
                Utf8Formatter.TryFormat(l, buf, out int written);
                writer.AttributeUtf8(attrNameUtf8, buf.AsSpan(0, written));
                break;
            }
            case byte[] raw:
            {
                string b64 = Convert.ToBase64String(raw);
                ReadOnlySpan<byte> b64Utf8 = EncodeTempUtf8(b64, out byte[]? b64Rented, out _);
                try { writer.AttributeUtf8(attrNameUtf8, b64Utf8); }
                finally { ReturnTemp(b64Rented); }
                break;
            }
            case DateTimeOffset dto:
                string fmt = dto.Offset == TimeSpan.Zero ? "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz";
                writer.Attribute(Encoding.UTF8.GetString(attrNameUtf8), dto.ToString(fmt, CultureInfo.InvariantCulture));
                break;
            default:
                writer.Attribute(Encoding.UTF8.GetString(attrNameUtf8), Convert.ToString(jsonVal, CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
    }

    private static ReadOnlySpan<byte> EncodeTempUtf8(string value, out byte[]? rented, out int length)
    {
        int maxBytes = s_utf8Strict.GetMaxByteCount(value.Length);
        byte[] buf = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            length = s_utf8Strict.GetBytes(value, buf);
            rented = buf;
            return buf.AsSpan(0, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buf, clearArray: true);
            rented = null;
            throw;
        }
    }

    private static void ReturnTemp(byte[]? rented)
    {
        if (rented is not null)
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
    }

    private static void WriteChildItem(Utf8XmlWriter writer, PropPlan prop, object item)
    {
        if (prop.IsXHtml)
        {
            string? xhtml = item is XHtml xh ? xh.Value : item as string;
            if (!string.IsNullOrEmpty(xhtml))
                ReplayXhtmlIntoWriter(writer, xhtml);
            return;
        }

        if (prop.Choice == ChoiceType.ResourceChoice && item is Resource nestedResource)
        {
            TypePlan nestedPlan = GetTypePlan(nestedResource.GetType());
            writer.StartElementUtf8(prop.NameUtf8);
            writer.StartElementUtf8(nestedPlan.NameUtf8);
            WriteObjectBody(writer, nestedResource, nestedPlan);
            writer.EndElement();
            writer.EndElement();
            return;
        }

        if (item is Base baseItem)
        {
            TypePlan itemPlan = GetTypePlan(baseItem.GetType());
            byte[] elemName = prop.Choice == ChoiceType.DatatypeChoice
                ? GetChoiceElementNameUtf8(prop, baseItem.GetType())
                : prop.NameUtf8;

            writer.StartElementUtf8(elemName);
            WriteObjectBody(writer, baseItem, itemPlan);
            writer.EndElement();
        }
    }

    private static byte[] GetChoiceElementNameUtf8(PropPlan prop, Type runtimeType)
    {
        return s_choiceNames.GetOrAdd((prop, runtimeType), static key =>
        {
            string typeName = s_fhirTypeNames.GetOrAdd(key.RuntimeType, static t =>
            {
                ClassMapping? cm = s_inspector.FindClassMapping(t);
                string raw = cm?.Name ?? t.Name;
                return raw.Length == 0 ? raw : char.ToUpperInvariant(raw[0]) + raw[1..];
            });
            return Encoding.UTF8.GetBytes(key.Prop.Name + typeName);
        });
    }

    private static void ReplayXhtmlIntoWriter(Utf8XmlWriter writer, string xhtml)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(s_utf8Strict.GetMaxByteCount(xhtml.Length));
        try
        {
            int len = s_utf8Strict.GetBytes(xhtml, rented);
            var reader = new Utf8XmlReader(rented.AsSpan(0, len), isFinalBlock: true, new Utf8XmlReaderState(s_readerOptions));
            int depth = 0;
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        writer.StartElementUtf8(reader.NameSpan);
                        depth++;
                        break;
                    case XmlTokenType.Attribute:
                    {
                        ReadOnlySpan<byte> attrVal = DecodeAttrValueSpan(ref reader, out byte[]? attrBuf);
                        try { writer.AttributeUtf8(reader.NameSpan, attrVal); }
                        finally { ReturnTemp(attrBuf); }
                        break;
                    }
                    case XmlTokenType.EndElement:
                        writer.EndElement();
                        depth--;
                        break;
                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                    {
                        ReadOnlySpan<byte> txtVal = DecodeTextValueSpan(ref reader, out byte[]? txtBuf);
                        try { writer.TextUtf8(txtVal); }
                        finally { ReturnTemp(txtBuf); }
                        break;
                    }
                    case XmlTokenType.Comment:
                        writer.Comment(reader.GetString());
                        break;
                    case XmlTokenType.XmlDeclaration:
                        break;
                    default:
                        throw new InvalidDataException($"Unsupported XHTML token '{reader.TokenType}' in FHIR narrative.");
                }
            }
            if (depth != 0)
                throw new InvalidDataException("Unbalanced XHTML narrative element.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private const int MaxDecodedSpanBytes = 16 * 1024 * 1024;

    private static ReadOnlySpan<byte> DecodeAttrValueSpan(ref Utf8XmlReader reader, out byte[]? rented)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            rented = null;
            return reader.ValueSpan;
        }
        int needed = checked((int)reader.ValueSpan.Length + 64);
        if (needed > MaxDecodedSpanBytes)
            throw new InvalidDataException("Decoded FHIR attribute/text value exceeds 16 MiB limit.");
        byte[]? buf = ArrayPool<byte>.Shared.Rent(Math.Max(needed, 256));
        try
        {
            int written;
            while (!reader.TryCopyValueTo(buf, out written))
            {
                int nextSize = checked(buf.Length * 2);
                if (nextSize > MaxDecodedSpanBytes)
                    throw new InvalidDataException("Decoded FHIR attribute/text value exceeds 16 MiB limit.");
                ArrayPool<byte>.Shared.Return(buf, clearArray: true);
                buf = null;
                buf = ArrayPool<byte>.Shared.Rent(nextSize);
            }
            rented = buf;
            return buf.AsSpan(0, written);
        }
        catch
        {
            ReturnTemp(buf);
            rented = null;
            throw;
        }
    }

    private static ReadOnlySpan<byte> DecodeTextValueSpan(ref Utf8XmlReader reader, out byte[]? rented)
        => DecodeAttrValueSpan(ref reader, out rented);

    private static void ReadObjectChildren(
        ref Utf8XmlReader reader,
        Base target,
        TypePlan plan,
        bool currentTokenReady,
        string? activeDefaultNs)
    {
        while (currentTokenReady || reader.Read())
        {
            currentTokenReady = false;
            switch (reader.TokenType)
            {
                case XmlTokenType.EndElement:
                    return;
                case XmlTokenType.Whitespace:
                case XmlTokenType.Comment:
                    continue;
                case XmlTokenType.StartElement:
                {
                    if (plan.HasXHtml && reader.LocalNameEquals(s_divUtf8))
                    {
                        string xhtml = CaptureXhtmlSubtree(ref reader);
                        PropPlan xhtmlProp = plan.XHtmlProp!;
                        xhtmlProp.Setter(target, xhtmlProp.NativeType == typeof(XHtml) ? new XHtml(xhtml) : xhtml);
                        continue;
                    }

                    ReadOnlySpan<byte> localSpan = reader.LocalNameSpan;
                    PropPlan? prop = plan.FindChild(localSpan, out Type? choiceDataType);
                    if (prop is null)
                    {
                        string name = reader.GetLocalName();
                        throw new InvalidDataException($"Unknown FHIR element '{name}' on '{plan.Name}'.");
                    }

                    if (prop.Choice == ChoiceType.ResourceChoice)
                    {
                        ReadResourceChoiceChild(ref reader, target, prop, activeDefaultNs);
                    }
                    else
                    {
                        Type childClrType = choiceDataType ?? prop.ElementClrType;
                        TypePlan childPlan = GetTypePlan(childClrType);
                        var childObj = (Base)childPlan.Factory();
                        string? childDefaultNs = activeDefaultNs;

                        bool childTokenReady = false;
                        while (reader.Read())
                        {
                            if (reader.TokenType == XmlTokenType.Attribute)
                            {
                                if (reader.NameEquals(s_xmlnsUtf8))
                                    childDefaultNs = reader.GetString();
                                else if (!reader.PrefixEquals(s_xmlnsUtf8))
                                    ApplyAttribute(childObj, childPlan, reader.GetLocalName(), reader.GetString());
                            }
                            else
                            {
                                childTokenReady = true;
                                break;
                            }
                        }

                        if (!childTokenReady || reader.TokenType != XmlTokenType.EndElement)
                            ReadObjectChildren(ref reader, childObj, childPlan, childTokenReady, childDefaultNs);

                        AssignChildValue(target, prop, childObj);
                    }
                    continue;
                }
                default:
                    throw new InvalidDataException($"Unexpected token '{reader.TokenType}' inside FHIR element '{plan.Name}'.");
            }
        }
    }

    private static void ReadResourceChoiceChild(ref Utf8XmlReader reader, Base target, PropPlan prop, string? activeDefaultNs)
    {
        // Skip wrapper attributes (only xmlns allowed).
        bool tokenReady = false;
        string? wrapperDefaultNs = activeDefaultNs;
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.Attribute)
            {
                if (reader.NameEquals(s_xmlnsUtf8))
                    wrapperDefaultNs = reader.GetString();
                else if (!reader.PrefixEquals(s_xmlnsUtf8))
                    throw new InvalidDataException($"Unexpected attribute on resource wrapper '{prop.Name}'.");
            }
            else
            {
                tokenReady = true;
                break;
            }
        }

        Resource? nested = null;
        while (tokenReady || reader.Read())
        {
            tokenReady = false;
            if (reader.TokenType == XmlTokenType.EndElement)
                break;
            if (reader.TokenType is XmlTokenType.Whitespace or XmlTokenType.Comment)
                continue;
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                string nestedName = reader.GetLocalName();
                TypePlan nestedPlan = GetResourcePlan(nestedName)
                    ?? throw new InvalidDataException($"Unknown contained/bundle FHIR resource '{nestedName}'.");
                nested = (Resource)nestedPlan.Factory();
                string? nestedDefaultNs = wrapperDefaultNs;
                bool nestedReady = false;
                while (reader.Read())
                {
                    if (reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (reader.NameEquals(s_xmlnsUtf8))
                            nestedDefaultNs = reader.GetString();
                        else if (!reader.PrefixEquals(s_xmlnsUtf8))
                            ApplyAttribute(nested, nestedPlan, reader.GetLocalName(), reader.GetString());
                    }
                    else
                    {
                        nestedReady = true;
                        break;
                    }
                }
                if (!nestedReady || reader.TokenType != XmlTokenType.EndElement)
                    ReadObjectChildren(ref reader, nested, nestedPlan, nestedReady, nestedDefaultNs);
                AssignChildValue(target, prop, nested);
            }
        }
    }

    private static string CaptureXhtmlSubtree(ref Utf8XmlReader reader)
    {
        ArrayBufferWriter<byte> buf = t_xhtmlBuffer ??= new ArrayBufferWriter<byte>(512);
        buf.Clear();
        Utf8XmlWriter writer = t_xhtmlWriter ??= new Utf8XmlWriter(buf, s_xhtmlWriterOptions);
        writer.Reset(buf, s_xhtmlWriterOptions);

        writer.StartElementUtf8(reader.NameSpan);
        int depth = 1;
        bool sawXmlns = false;

        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.Attribute)
            {
                if (reader.NameEquals(s_xmlnsUtf8))
                {
                    string ns = reader.GetString();
                    if (!string.Equals(ns, "http://www.w3.org/1999/xhtml", StringComparison.Ordinal))
                        throw new InvalidDataException($"FHIR XHTML narrative must declare xmlns='http://www.w3.org/1999/xhtml', found '{ns}'.");
                    sawXmlns = true;
                }
                ReadOnlySpan<byte> rootAttrVal = DecodeAttrValueSpan(ref reader, out byte[]? attrBuf);
                try { writer.AttributeUtf8(reader.NameSpan, rootAttrVal); }
                finally { ReturnTemp(attrBuf); }
                continue;
            }
            if (!sawXmlns)
            {
                writer.AttributeUtf8(s_xmlnsUtf8, s_xhtmlNsUtf8);
                sawXmlns = true;
            }
            goto handleToken;
        }

        handleToken:
        bool ready = true;
        while (depth > 0 && (ready || reader.Read()))
        {
            ready = false;
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    writer.StartElementUtf8(reader.NameSpan);
                    depth++;
                    break;
                case XmlTokenType.Attribute:
                {
                    ReadOnlySpan<byte> attrVal = DecodeAttrValueSpan(ref reader, out byte[]? attrBuf);
                    try { writer.AttributeUtf8(reader.NameSpan, attrVal); }
                    finally { ReturnTemp(attrBuf); }
                    break;
                }
                case XmlTokenType.EndElement:
                    writer.EndElement();
                    depth--;
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.Whitespace:
                {
                    ReadOnlySpan<byte> txtVal = DecodeTextValueSpan(ref reader, out byte[]? txtBuf);
                    try { writer.TextUtf8(txtVal); }
                    finally { ReturnTemp(txtBuf); }
                    break;
                }
                case XmlTokenType.Comment:
                    writer.Comment(reader.GetString());
                    break;
                default:
                    throw new InvalidDataException($"Unexpected token '{reader.TokenType}' inside FHIR XHTML narrative.");
            }
        }

        if (depth != 0)
            throw new InvalidDataException("Unbalanced FHIR XHTML narrative element.");

        writer.Flush();
        string xhtml = s_utf8Strict.GetString(buf.WrittenSpan);
        if (buf.Capacity > 1024 * 1024)
            t_xhtmlBuffer = null;
        return xhtml;
    }

    private static void ApplyAttribute(Base target, TypePlan plan, string name, string value)
    {
        if (string.Equals(name, "id", StringComparison.Ordinal))
        {
            if (target is Element elem)
                elem.ElementId = value;
            else if (target is Resource res)
                res.Id = value;
            return;
        }

        if (string.Equals(name, "value", StringComparison.Ordinal) && target is PrimitiveType prim)
        {
            SetPrimitiveValue(prim, value);
            return;
        }

        PropPlan? prop = plan.FindAttr(name);
        if (prop is null)
            throw new InvalidDataException($"Unknown FHIR attribute '{name}' on '{plan.Name}'.");

        if (prop.NativeType == typeof(string))
            prop.Setter(target, value);
        else if (prop.ElementClrType.IsAssignableTo(typeof(PrimitiveType)))
        {
            var p = (PrimitiveType)GetTypePlan(prop.ElementClrType).Factory();
            SetPrimitiveValue(p, value);
            prop.Setter(target, p);
        }
        else
        {
            prop.Setter(target, value);
        }
    }

    private static void SetPrimitiveValue(PrimitiveType prim, string rawValue)
    {
        switch (prim)
        {
            case FhirBoolean fb:
                if (string.Equals(rawValue, "true", StringComparison.Ordinal))
                    fb.Value = true;
                else if (string.Equals(rawValue, "false", StringComparison.Ordinal))
                    fb.Value = false;
                else
                    throw new FormatException("FHIR boolean value must be lowercase 'true' or 'false'.");
                return;
            case FhirDecimal fd:
                if (rawValue.Length > 0 && rawValue[0] == '+')
                    throw new FormatException("FHIR decimal must not have a leading '+'.");
                fd.JsonValue = decimal.Parse(rawValue, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
                return;
            case Integer fi:
                fi.Value = int.Parse(rawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                return;
            case PositiveInt pi:
                int pVal = int.Parse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture);
                if (pVal <= 0) throw new FormatException("FHIR positiveInt must be >= 1.");
                pi.Value = pVal;
                return;
            case UnsignedInt ui:
                int uVal = int.Parse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture);
                if (uVal < 0) throw new FormatException("FHIR unsignedInt must be >= 0.");
                ui.Value = uVal;
                return;
            case Base64Binary b64:
                b64.JsonValue = rawValue;
                return;
            case Instant inst:
                inst.JsonValue = rawValue;
                return;
            default:
                prim.JsonValue = rawValue;
                return;
        }
    }

    private static void AssignChildValue(Base target, PropPlan prop, Base value)
    {
        if (prop.IsCollection)
        {
            if (prop.Getter(target) is not IList list)
            {
                list = (IList)prop.ListFactory!();
                prop.Setter(target, list);
            }
            list.Add(value);
        }
        else
        {
            prop.Setter(target, value);
        }
    }

    private static TypePlan GetTypePlan(Type type) => s_typePlans.GetOrAdd(type, BuildTypePlan);

    private static TypePlan? GetResourcePlan(string fhirName) =>
        s_resourcePlans.GetOrAdd(fhirName, static name =>
        {
            ClassMapping? cm = s_inspector.FindClassMapping(name);
            return cm is not null && cm.IsResource ? GetTypePlan(cm.NativeType) : null;
        });

    private static TypePlan BuildTypePlan(Type type)
    {
        ClassMapping? cm = s_inspector.FindClassMapping(type);
        if (cm is null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Code<>))
            cm = s_inspector.FindClassMapping(typeof(Code));
        if (cm is null)
            throw new InvalidOperationException($"No Firely ClassMapping found for '{type.FullName}'.");

        var attrs = new List<PropPlan>();
        var children = new List<PropPlan>();
        var choicePrefixes = new List<PropPlan>();
        PropPlan? xhtmlProp = null;

        IOrderedEnumerable<PropertyMapping> ordered = cm.PropertyMappings.OrderBy(static p => p.Order ?? int.MaxValue);
        foreach (PropertyMapping pm in ordered)
        {
            if (pm.NativeProperty is not { CanRead: true } pi) continue;

            Func<object, object?> getter = CompileGetter(pi);
            Action<object, object?> setter = pi.CanWrite ? CompileSetter(pi) : static (_, _) => { };
            Type elemType = pm.IsCollection ? pm.ImplementingType : pi.PropertyType;
            Func<object>? listFactory = pm.IsCollection ? CompileFactory(typeof(List<>).MakeGenericType(pm.ImplementingType)) : null;

            bool isAttr = pm.SerializationHint == XmlRepresentation.XmlAttr;
            bool isXhtml = pm.SerializationHint == XmlRepresentation.XHtml;

            var plan = new PropPlan(
                pm.Name,
                Encoding.UTF8.GetBytes(pm.Name),
                pm.Choice,
                pm.IsCollection,
                isAttr,
                isXhtml,
                pi.PropertyType,
                elemType,
                getter,
                setter,
                listFactory);

            if (isAttr)
                attrs.Add(plan);
            else
            {
                children.Add(plan);
                if (isXhtml)
                    xhtmlProp = plan;
                if (pm.Choice == ChoiceType.DatatypeChoice)
                    choicePrefixes.Add(plan);
            }
        }

        // Longest choice prefix first avoids ambiguous prefix collisions.
        choicePrefixes.Sort(static (a, b) => b.NameUtf8.Length.CompareTo(a.NameUtf8.Length));

        Func<object> factory = type.IsAbstract ? static () => throw new InvalidOperationException("Cannot instantiate abstract FHIR type.") : CompileFactory(type);
        return new TypePlan(cm.Name, Encoding.UTF8.GetBytes(cm.Name), factory, [.. attrs], [.. children], [.. choicePrefixes], xhtmlProp);
    }

    private static Func<object> CompileFactory(Type type)
    {
        ConstructorInfo? ctor = type.GetConstructor(Type.EmptyTypes);
        if (ctor is null)
            return () => Activator.CreateInstance(type)!;
        return LinqExpression.Lambda<Func<object>>(LinqExpression.Convert(LinqExpression.New(ctor), typeof(object))).Compile();
    }

    private static Func<object, object?> CompileGetter(PropertyInfo pi)
    {
        ParameterExpression param = LinqExpression.Parameter(typeof(object), "target");
        MemberExpression access = LinqExpression.Property(LinqExpression.Convert(param, pi.DeclaringType!), pi);
        return LinqExpression.Lambda<Func<object, object?>>(LinqExpression.Convert(access, typeof(object)), param).Compile();
    }

    private static Action<object, object?> CompileSetter(PropertyInfo pi)
    {
        ParameterExpression target = LinqExpression.Parameter(typeof(object), "target");
        ParameterExpression value = LinqExpression.Parameter(typeof(object), "value");
        MethodInfo setMethod = pi.GetSetMethod(nonPublic: false) ?? pi.GetSetMethod(nonPublic: true)!;
        MethodCallExpression call = LinqExpression.Call(
            LinqExpression.Convert(target, pi.DeclaringType!),
            setMethod,
            LinqExpression.Convert(value, pi.PropertyType));
        return LinqExpression.Lambda<Action<object, object?>>(call, target, value).Compile();
    }

    private sealed class TypePlan(
        string name,
        byte[] nameUtf8,
        Func<object> factory,
        PropPlan[] attrProps,
        PropPlan[] childProps,
        PropPlan[] choicePrefixes,
        PropPlan? xhtmlProp)
    {
        public string Name { get; } = name;
        public byte[] NameUtf8 { get; } = nameUtf8;
        public Func<object> Factory { get; } = factory;
        public PropPlan[] AttrProps { get; } = attrProps;
        public PropPlan[] ChildProps { get; } = childProps;
        public PropPlan? XHtmlProp { get; } = xhtmlProp;
        public bool HasXHtml => XHtmlProp is not null;

        public PropPlan? FindAttr(string attrName)
        {
            for (int i = 0; i < AttrProps.Length; i++)
            {
                if (string.Equals(AttrProps[i].Name, attrName, StringComparison.Ordinal))
                    return AttrProps[i];
            }
            return null;
        }

        public PropPlan? FindChild(ReadOnlySpan<byte> localNameUtf8, out Type? choiceDataType)
        {
            for (int i = 0; i < ChildProps.Length; i++)
            {
                PropPlan candidate = ChildProps[i];
                if (candidate.Choice == ChoiceType.DatatypeChoice) continue;
                if (candidate.NameUtf8.Length == localNameUtf8.Length &&
                    candidate.NameUtf8.AsSpan().SequenceEqual(localNameUtf8))
                {
                    choiceDataType = null;
                    return candidate;
                }
            }

            if (choicePrefixes.Length > 0)
            {
                for (int i = 0; i < choicePrefixes.Length; i++)
                {
                    PropPlan cp = choicePrefixes[i];
                    if (localNameUtf8.Length > cp.NameUtf8.Length &&
                        localNameUtf8.StartsWith(cp.NameUtf8))
                    {
                        string suffix = Encoding.UTF8.GetString(localNameUtf8[cp.NameUtf8.Length..]);
                        string fhirTypeName = char.IsUpper(suffix[0]) ? char.ToLowerInvariant(suffix[0]) + suffix[1..] : suffix;
                        ClassMapping? cm = s_inspector.FindClassMapping(fhirTypeName) ?? s_inspector.FindClassMapping(suffix);
                        if (cm is not null)
                        {
                            choiceDataType = cm.NativeType;
                            return cp;
                        }
                    }
                }
            }

            choiceDataType = null;
            return null;
        }
    }

    private sealed class PropPlan(
        string name,
        byte[] nameUtf8,
        ChoiceType choice,
        bool isCollection,
        bool isXmlAttr,
        bool isXHtml,
        Type nativeType,
        Type elementClrType,
        Func<object, object?> getter,
        Action<object, object?> setter,
        Func<object>? listFactory)
    {
        public string Name { get; } = name;
        public byte[] NameUtf8 { get; } = nameUtf8;
        public ChoiceType Choice { get; } = choice;
        public bool IsCollection { get; } = isCollection;
        public bool IsXmlAttr { get; } = isXmlAttr;
        public bool IsXHtml { get; } = isXHtml;
        public Type NativeType { get; } = nativeType;
        public Type ElementClrType { get; } = elementClrType;
        public Func<object, object?> Getter { get; } = getter;
        public Action<object, object?> Setter { get; } = setter;
        public Func<object>? ListFactory { get; } = listFactory;
    }
}
