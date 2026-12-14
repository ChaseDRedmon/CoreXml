using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

/// <summary>Buffered, opt-in System.Text.Xml v1 reference graphs. Not a DataContractSerializer format.</summary>
/// <remarks>Supports non-null, concrete mutable objects with writable object, string, int and bool elements.
/// The complete metadata graph must qualify. Each mapped element is required exactly once, including nulls.
/// Maximums per document: 16 MiB of input or output, 64 element levels, 4,096 identities,
/// 128 object contracts and 64 members per contract. Smaller configured XML limits still apply.
/// Does not change ordinary <see cref="XmlSerializer"/> behavior or support its full contract surface.</remarks>
public static class XmlReferenceSerializer
{
    private const string References = "urn:system-text-xml:references:v1";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxDepth = 64;
    private const int MaxIds = 4096;
    private const int MaxContracts = 128;
    private const int MaxMembers = 64;

    /// <summary>Writes a reference graph as UTF-8. Freezes supplied options.</summary>
    [RequiresUnreferencedCode("XML reference contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML reference contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerOptions? options = null) where T : class =>
        Write(value, options ?? XmlSerializer.DefaultOptions);

    /// <summary>Writes a reference graph using only the supplied context's metadata.</summary>
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerContext context) where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        return Write(value, context.Options);
    }

    /// <summary>Reads one complete reference graph. Freezes supplied options.</summary>
    [RequiresUnreferencedCode("XML reference contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML reference contracts may require runtime code generation.")]
    public static T Deserialize<T>(ReadOnlySpan<byte> xml, XmlSerializerOptions? options = null) where T : class =>
        Read<T>(xml, options ?? XmlSerializer.DefaultOptions);

    /// <summary>Reads one complete reference graph using only the supplied context's metadata.</summary>
    public static T Deserialize<T>(ReadOnlySpan<byte> xml, XmlSerializerContext context) where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        return Read<T>(xml, context.Options);
    }

    private static bool IsLeaf(Type type) => type == typeof(string) || type == typeof(int) || type == typeof(bool);

    // Qualify the entire declared graph, including null edges, before touching the model or the input.
    // Record each type before following its edges, so recursive contracts consume only one slot.
    private static Dictionary<Type, XmlTypeInfo> Bind(Type root, XmlSerializerOptions options)
    {
        options.MakeReadOnly();
        if (options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver or XmlSerializerContext) ||
            options.Converters.Count != 0 || options.UnionClassifiers.Count != 0 ||
            options.IgnoreReferenceCycles || options.AllowDtd || options.AllowLatin1AndWindows1252 ||
            options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never || options.WriteIndented ||
            options.UsesNestedDiscriminator || options.InferClosedTypePolymorphism ||
            options.RespectNullableAnnotations || options.PropertyNameCaseInsensitive ||
            options.PreserveInitOnlyPropertyDefaults || options.PropertyNamingPolicy is not null ||
            options.DictionaryKeyPolicy is not null || options.UseCollectionPropertyNameAsItemName)
            throw new NotSupportedException("The selected options are outside the XML reference graph profile.");

        var contracts = new Dictionary<Type, XmlTypeInfo>();
        var pending = new Queue<Type>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out Type? type))
        {
            if (contracts.ContainsKey(type)) continue;
            if (contracts.Count >= MaxContracts || !type.IsClass || type.IsAbstract || type == typeof(object) ||
                type.ContainsGenericParameters || Scalar.IsSupported(type) || typeof(Delegate).IsAssignableFrom(type) ||
                typeof(IEnumerable).IsAssignableFrom(type) || options.GetCollection(type) != CollectionShape.None)
                throw new NotSupportedException($"'{type}' is not an admitted XML reference graph object.");

            XmlTypeInfo info = options.GetTypeInfoCore(type);
            if (info.CreateObject is null || info.CreateObjectWithArgs is not null || info.HasCallbacks ||
                info.DerivedTypes is not null || info.PolymorphicBase is not null || info.IsUnion ||
                info.Converter is not null || info.ExtensionData is not null || info.HasPopulateProperties ||
                info.PropertyArray.Length > MaxMembers)
                throw new NotSupportedException($"Unsupported XML reference contract for '{type}'.");

            CheckName(info.RootName.Name, info.RootName.Namespace, options);
            contracts.Add(type, info);
            foreach (XmlPropertyInfo member in info.PropertyArray)
            {
                if (member.Kind != XmlMemberKind.Element || member.Set is null || member.Converter is not null ||
                    member.ShouldSerialize is not null || member.IgnoreCondition is not (null or XmlIgnoreCondition.Never) ||
                    member.CollectionItemName is not null || member.IsUnwrappedCollection || member.AsyncEnumeratorFactory is not null)
                    throw new NotSupportedException($"Unsupported XML reference member '{type}.{member.Name}'.");
                CheckName(member.Name, member.NamespaceUri, options);
                if (!IsLeaf(member.PropertyType)) pending.Enqueue(member.PropertyType);
            }
        }
        return contracts;
    }

    private static void CheckName(string name, string ns, XmlSerializerOptions options)
    {
        if (!XmlNameCharacters.IsNCName(name, options.FourthEdition) ||
            ns is References or Xsi or Xmlns or "http://www.w3.org/XML/1998/namespace")
            throw new NotSupportedException($"Invalid or reserved XML reference name '{{{ns}}}{name}'.");
        Utf8XmlWriter.ValidateCharacters(ns);
    }

    private static byte[] Write<T>(T value, XmlSerializerOptions options) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        var contracts = Bind(typeof(T), options);
        XmlExpandedName root = contracts[typeof(T)].RootName;
        var ids = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var output = new BoundedOutput();
        using (CoreXmlWriter writer = options.CreateCandidateWriter(output))
            WriteElement(writer, root.Name, root.Namespace, typeof(T), value, contracts, ids, Math.Min(MaxDepth, options.MaxDepth));
        if (Encoding.UTF8.GetCharCount(output.Written) > options.MaxCharactersInDocument)
            throw new XmlProcessingException("XML reference graph exceeds MaxCharactersInDocument.");
        return output.Written.ToArray();
    }

    private static void WriteElement(CoreXmlWriter writer, string name, string ns, Type type, object? value,
        Dictionary<Type, XmlTypeInfo> contracts, Dictionary<object, int> ids, int remainingDepth)
    {
        if (remainingDepth == 0) throw new XmlProcessingException("XML reference graph exceeds its depth limit.");
        writer.WriteStartElement(name, ns);
        if (value is null)
        {
            if (type.IsValueType) throw new XmlProcessingException("A value-type member cannot be null.");
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
        }
        else if (value.GetType() != type)
            throw new NotSupportedException("XML reference graphs require exact runtime types.");
        else if (IsLeaf(type))
            writer.WriteString(Scalar.Format(value, type));
        else if (ids.TryGetValue(value, out int existing))
            writer.WriteAttributeString("r", "ref", References, existing.ToString(CultureInfo.InvariantCulture));
        else
        {
            if (ids.Count >= MaxIds) throw new XmlProcessingException("Too many XML reference identities.");
            int id = ids.Count + 1;
            ids.Add(value, id);
            writer.WriteAttributeString("r", "id", References, id.ToString(CultureInfo.InvariantCulture));
            foreach (XmlPropertyInfo member in contracts[type].PropertyArray)
                WriteElement(writer, member.Name, member.NamespaceUri, member.PropertyType, member.Get(value),
                    contracts, ids, remainingDepth - 1);
        }
        writer.WriteEndElement();
    }

    // The usual synchronous writer accepts an unlimited sink. Bound growth before requesting storage.
    private sealed class BoundedOutput : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        internal ReadOnlySpan<byte> Written => _buffer.WrittenSpan;
        public void Advance(int count) { Check(count); _buffer.Advance(count); }
        public Memory<byte> GetMemory(int sizeHint = 0) { Check(sizeHint); return _buffer.GetMemory(sizeHint); }
        public Span<byte> GetSpan(int sizeHint = 0) { Check(sizeHint); return _buffer.GetSpan(sizeHint); }
        private void Check(int bytes)
        {
            if (bytes > MaxBytes - _buffer.WrittenCount)
                throw new XmlProcessingException("XML reference output exceeds 16 MiB.");
        }
    }

    // Stage values and links, including references back to the current object. No model factory or
    // setter runs until the whole document has been checked. Allocate all targets before wiring links.
    private sealed class Pending(XmlTypeInfo info)
    {
        internal readonly XmlTypeInfo Info = info;
        internal readonly object?[] Values = new object?[info.PropertyArray.Length];
        internal object? Instance;
    }

    private static T Read<T>(ReadOnlySpan<byte> xml, XmlSerializerOptions options) where T : class
    {
        if (xml.Length > MaxBytes) throw new XmlProcessingException("XML reference input exceeds 16 MiB.");
        var contracts = Bind(typeof(T), options);
        XmlExpandedName root = contracts[typeof(T)].RootName;
        var ids = new Dictionary<int, Pending>();
        using var input = new MemoryStream(xml.ToArray(), writable: false);
        using CoreXmlReader reader = options.CreateReader(input);
        if (reader.MoveToContent() != CoreXmlNodeType.Element ||
            !string.Equals(reader.LocalName, root.Name, StringComparison.Ordinal) ||
            !string.Equals(reader.NamespaceURI, root.Namespace, StringComparison.Ordinal))
            throw Error(reader, "Expected the declared XML reference root.");

        var result = (Pending?)ReadElement(reader, typeof(T), contracts, ids) ??
            throw Error(reader, "The XML reference root cannot be null.");
        if (reader.MoveToContent() != CoreXmlNodeType.None || !reader.EOF)
            throw Error(reader, "Unexpected content after the XML reference root.");
        XmlSerializer.ThrowIfReaderFailed(reader);

        var instances = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (Pending entry in ids.Values)
        {
            entry.Instance = entry.Info.CreateObject!();
            if (entry.Instance?.GetType() != entry.Info.Type || !instances.Add(entry.Instance))
                throw new NotSupportedException("XML reference factories must produce fresh objects of the exact declared type.");
        }
        foreach (Pending entry in ids.Values)
        {
            for (int i = 0; i < entry.Values.Length; i++)
            {
                object? value = entry.Values[i];
                entry.Info.PropertyArray[i].Set!(entry.Instance!, value is Pending link ? link.Instance : value);
            }
        }
        return (T)result.Instance!;
    }

    private static object? ReadElement(CoreXmlReader reader, Type type,
        Dictionary<Type, XmlTypeInfo> contracts, Dictionary<int, Pending> ids)
    {
        if (reader.Depth >= MaxDepth) throw Error(reader, "XML reference graph exceeds its depth limit.");
        (Metadata kind, int id) = ReadMetadata(reader);
        if (kind == Metadata.Nil)
        {
            if (type.IsValueType) throw Error(reader, "A value-type member cannot be nil.");
            ConsumeEmpty(reader);
            return null;
        }
        if (IsLeaf(type))
        {
            if (kind != Metadata.None) throw Error(reader, "Scalar members cannot carry reference metadata.");
            string text = reader.ReadElementContentAsString();
            try { return Scalar.Parse(text, type); }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw Error(reader, "Invalid XML reference scalar.", ex);
            }
        }
        if (kind == Metadata.Ref)
        {
            if (!ids.TryGetValue(id, out Pending? target) || target.Info.Type != type)
                throw Error(reader, "Unresolved, forward or incompatible XML reference.");
            ConsumeEmpty(reader);
            return target;
        }
        if (kind != Metadata.Id || ids.ContainsKey(id))
            throw Error(reader, "Each object definition requires a unique XML reference ID.");

        XmlTypeInfo info = contracts[type];
        var entry = new Pending(info);
        ids.Add(id, entry);
        bool empty = reader.IsEmptyElement;
        reader.Read();
        int count = 0;
        if (!empty)
        {
            ulong seen = 0;
            while (reader.MoveToContent() == CoreXmlNodeType.Element)
            {
                if (!info.Lookup.TryGetValue((reader.LocalName, reader.NamespaceURI, XmlMemberKind.Element), out int i) ||
                    (seen & (1UL << i)) != 0)
                    throw Error(reader, "Unexpected or duplicate XML reference member.");
                seen |= 1UL << i;
                count++;
                entry.Values[i] = ReadElement(reader, info.PropertyArray[i].PropertyType, contracts, ids);
            }
            if (reader.NodeType != CoreXmlNodeType.EndElement) throw Error(reader, "Expected the object end element.");
            reader.Read();
        }
        if (count != entry.Values.Length) throw Error(reader, "Missing XML reference member.");
        return entry;
    }

    private enum Metadata { None, Id, Ref, Nil }

    private static (Metadata Kind, int Id) ReadMetadata(CoreXmlReader reader)
    {
        Metadata kind = Metadata.None;
        int id = 0;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) continue;
                if (kind != Metadata.None) throw Error(reader, "Mixed or repeated XML reference metadata.");
                kind = (reader.NamespaceURI, reader.LocalName) switch
                {
                    (References, "id") => Metadata.Id,
                    (References, "ref") => Metadata.Ref,
                    (Xsi, "nil") when reader.Value is "true" or "1" => Metadata.Nil,
                    _ => throw Error(reader, "Unexpected XML reference attribute or nil value.")
                };
                if (kind != Metadata.Nil)
                {
                    string value = reader.Value;
                    if (value.Length is 0 or > 4 || value[0] == '0' || value.AsSpan().ContainsAnyExceptInRange('0', '9') ||
                        !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id > MaxIds)
                        throw Error(reader, "XML reference IDs must be decimal integers from 1 to 4096.");
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return (kind, id);
    }

    private static void ConsumeEmpty(CoreXmlReader reader)
    {
        bool empty = reader.IsEmptyElement;
        reader.Read();
        if (empty) return;
        if (reader.NodeType != CoreXmlNodeType.EndElement)
            throw Error(reader, "XML references and nil elements must be empty.");
        reader.Read();
    }

    private static XmlProcessingException Error(CoreXmlReader reader, string message, Exception? inner = null) =>
        new(message, inner, reader.LineNumber, reader.LinePosition, reader.BaseURI);
}
