using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Xml.Linq;

namespace CoreXml.Serialization.Metadata;

internal enum XmlExtensionDataKind
{
    StringObjectDictionary,
    StringObjectReadOnlyDictionary,
    StringStringDictionary,
    StringStringReadOnlyDictionary,
    StringXElementDictionary,
    StringXElementReadOnlyDictionary,
    XNameXElementDictionary,
    XNameXElementReadOnlyDictionary,
    XElementContainer,
    XElementList,
    XElementReadOnlyList,
    ExtensionDataObject
}

internal sealed class XmlExtensionDataInfo
{
    internal XmlExtensionDataInfo(
        Type memberType,
        Func<object, object?> get,
        Action<object, object?>? set,
        XmlExtensionDataKind kind)
    {
        ArgumentNullException.ThrowIfNull(memberType);
        ArgumentNullException.ThrowIfNull(get);
        MemberType = memberType;
        Get = get;
        Set = set;
        Kind = kind;
    }

    private static readonly ConditionalWeakTable<ExtensionDataObject, List<XElement>> s_dataContractExtensionData = [];

    internal Type MemberType { get; }
    internal Func<object, object?> Get { get; }
    internal Action<object, object?>? Set { get; }
    internal XmlExtensionDataKind Kind { get; }
    internal bool CapturesAttributes => Kind == XmlExtensionDataKind.XElementContainer;

    internal static bool TryClassify(Type memberType, out XmlExtensionDataKind kind)
    {
        if (memberType == typeof(IDictionary<string, object?>) || memberType == typeof(Dictionary<string, object?>))
        {
            kind = XmlExtensionDataKind.StringObjectDictionary;
            return true;
        }
        if (memberType == typeof(IReadOnlyDictionary<string, object?>))
        {
            kind = XmlExtensionDataKind.StringObjectReadOnlyDictionary;
            return true;
        }
        if (memberType == typeof(IDictionary<string, string?>) || memberType == typeof(Dictionary<string, string?>))
        {
            kind = XmlExtensionDataKind.StringStringDictionary;
            return true;
        }
        if (memberType == typeof(IReadOnlyDictionary<string, string?>))
        {
            kind = XmlExtensionDataKind.StringStringReadOnlyDictionary;
            return true;
        }
        if (memberType == typeof(IDictionary<string, XElement>) || memberType == typeof(Dictionary<string, XElement>))
        {
            kind = XmlExtensionDataKind.StringXElementDictionary;
            return true;
        }
        if (memberType == typeof(IReadOnlyDictionary<string, XElement>))
        {
            kind = XmlExtensionDataKind.StringXElementReadOnlyDictionary;
            return true;
        }
        if (memberType == typeof(IDictionary<XName, XElement>) || memberType == typeof(Dictionary<XName, XElement>))
        {
            kind = XmlExtensionDataKind.XNameXElementDictionary;
            return true;
        }
        if (memberType == typeof(IReadOnlyDictionary<XName, XElement>))
        {
            kind = XmlExtensionDataKind.XNameXElementReadOnlyDictionary;
            return true;
        }
        if (memberType == typeof(XElement))
        {
            kind = XmlExtensionDataKind.XElementContainer;
            return true;
        }
        if (memberType == typeof(IList<XElement>) || memberType == typeof(List<XElement>))
        {
            kind = XmlExtensionDataKind.XElementList;
            return true;
        }
        if (memberType == typeof(IReadOnlyList<XElement>))
        {
            kind = XmlExtensionDataKind.XElementReadOnlyList;
            return true;
        }
        if (memberType == typeof(ExtensionDataObject))
        {
            kind = XmlExtensionDataKind.ExtensionDataObject;
            return true;
        }
        kind = default;
        return false;
    }

    internal static XmlExtensionDataInfo Create(Type memberType, Func<object, object?> get, Action<object, object?>? set)
    {
        if (!TryClassify(memberType, out XmlExtensionDataKind kind))
            throw new NotSupportedException($"Unsupported [XmlExtensionData] member type '{memberType}'.");
        if (kind is XmlExtensionDataKind.StringObjectReadOnlyDictionary
            or XmlExtensionDataKind.StringStringReadOnlyDictionary
            or XmlExtensionDataKind.StringXElementReadOnlyDictionary
            or XmlExtensionDataKind.XNameXElementReadOnlyDictionary
            or XmlExtensionDataKind.XElementReadOnlyList && set is null)
            throw new InvalidOperationException($"Read-only [XmlExtensionData] member of type '{memberType}' requires a writable setter for deserialization.");
        return new XmlExtensionDataInfo(memberType, get, set, kind);
    }

    internal object? BeginRead(object instance)
    {
        object? existing = Get(instance);
        return Kind switch
        {
            XmlExtensionDataKind.StringObjectDictionary => existing as IDictionary<string, object?> ?? CreateAndAssign(instance, new Dictionary<string, object?>(StringComparer.Ordinal)),
            XmlExtensionDataKind.StringObjectReadOnlyDictionary => CopyOrCreateReadOnlyDict<string, object?>(existing as IReadOnlyDictionary<string, object?>, StringComparer.Ordinal),
            XmlExtensionDataKind.StringStringDictionary => existing as IDictionary<string, string?> ?? CreateAndAssign(instance, new Dictionary<string, string?>(StringComparer.Ordinal)),
            XmlExtensionDataKind.StringStringReadOnlyDictionary => CopyOrCreateReadOnlyDict<string, string?>(existing as IReadOnlyDictionary<string, string?>, StringComparer.Ordinal),
            XmlExtensionDataKind.StringXElementDictionary => existing as IDictionary<string, XElement> ?? CreateAndAssign(instance, new Dictionary<string, XElement>(StringComparer.Ordinal)),
            XmlExtensionDataKind.StringXElementReadOnlyDictionary => CopyOrCreateReadOnlyDict<string, XElement>(existing as IReadOnlyDictionary<string, XElement>, StringComparer.Ordinal),
            XmlExtensionDataKind.XNameXElementDictionary => existing as IDictionary<XName, XElement> ?? CreateAndAssign(instance, new Dictionary<XName, XElement>()),
            XmlExtensionDataKind.XNameXElementReadOnlyDictionary => CopyOrCreateReadOnlyDict<XName, XElement>(existing as IReadOnlyDictionary<XName, XElement>, comparer: null),
            XmlExtensionDataKind.XElementContainer => existing as XElement ?? CreateAndAssign(instance, new XElement("ExtensionData")),
            XmlExtensionDataKind.XElementList => existing as IList<XElement> ?? CreateAndAssign(instance, new List<XElement>()),
            XmlExtensionDataKind.XElementReadOnlyList => existing is IReadOnlyList<XElement> roList ? [.. roList] : new List<XElement>(),
            XmlExtensionDataKind.ExtensionDataObject => BeginDataContractExtensionDataRead(instance, existing),
            _ => throw new InvalidOperationException()
        };
    }

    internal void CommitRead(object instance, object? buffer)
    {
        if (buffer is null) return;
        if (Kind is XmlExtensionDataKind.StringObjectReadOnlyDictionary
            or XmlExtensionDataKind.StringStringReadOnlyDictionary
            or XmlExtensionDataKind.StringXElementReadOnlyDictionary
            or XmlExtensionDataKind.XNameXElementReadOnlyDictionary
            or XmlExtensionDataKind.XElementReadOnlyList)
        {
            if (Set is null)
                throw new InvalidOperationException($"Read-only [XmlExtensionData] member of type '{MemberType}' requires a setter.");
            Set(instance, buffer);
        }
    }

    private List<XElement> BeginDataContractExtensionDataRead(object instance, object? existing)
    {
        if (existing is not ExtensionDataObject edo)
        {
            edo = (ExtensionDataObject)RuntimeHelpers.GetUninitializedObject(typeof(ExtensionDataObject));
            CreateAndAssign(instance, edo);
        }
        return s_dataContractExtensionData.GetOrCreateValue(edo);
    }

    private object CreateAndAssign(object instance, object created)
    {
        if (Set is null)
            throw new InvalidOperationException($"Null [XmlExtensionData] member of type '{MemberType}' requires a setter or pre-initialized instance.");
        Set(instance, created);
        return created;
    }

    private static Dictionary<TKey, TValue> CopyOrCreateReadOnlyDict<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? existing,
        IEqualityComparer<TKey>? comparer) where TKey : notnull
    {
#pragma warning disable IDE0028 // Conditional expression has no target type for []
        var copy = comparer is not null ? new Dictionary<TKey, TValue>(comparer) : new Dictionary<TKey, TValue>();
#pragma warning restore IDE0028
        if (existing is not null)
        {
            foreach (KeyValuePair<TKey, TValue> entry in existing)
                copy[entry.Key] = entry.Value;
        }
        return copy;
    }

    internal void CaptureAttribute(object buffer, string localName, string ns, string value)
    {
        if (Kind != XmlExtensionDataKind.XElementContainer)
            return;
        var container = (XElement)buffer;
        XName attrName = ns.Length == 0 ? XName.Get(localName) : XNamespace.Get(ns) + localName;
        container.SetAttributeValue(attrName, value);
    }

    internal void CaptureElement(object buffer, XElement element, bool isNil)
    {
        switch (Kind)
        {
            case XmlExtensionDataKind.XElementContainer:
                ((XElement)buffer).Add(element);
                break;
            case XmlExtensionDataKind.XElementList:
                ((IList<XElement>)buffer).Add(element);
                break;
            case XmlExtensionDataKind.XElementReadOnlyList:
            case XmlExtensionDataKind.ExtensionDataObject:
                ((List<XElement>)buffer).Add(element);
                break;
            case XmlExtensionDataKind.XNameXElementDictionary:
                ((IDictionary<XName, XElement>)buffer)[element.Name] = element;
                break;
            case XmlExtensionDataKind.XNameXElementReadOnlyDictionary:
                ((Dictionary<XName, XElement>)buffer)[element.Name] = element;
                break;
            case XmlExtensionDataKind.StringXElementDictionary:
                ((IDictionary<string, XElement>)buffer)[FormatClarkKey(element.Name)] = element;
                break;
            case XmlExtensionDataKind.StringXElementReadOnlyDictionary:
                ((Dictionary<string, XElement>)buffer)[FormatClarkKey(element.Name)] = element;
                break;
            case XmlExtensionDataKind.StringStringDictionary:
                ((IDictionary<string, string?>)buffer)[FormatClarkKey(element.Name)] = ToStringValue(element, isNil);
                break;
            case XmlExtensionDataKind.StringStringReadOnlyDictionary:
                ((Dictionary<string, string?>)buffer)[FormatClarkKey(element.Name)] = ToStringValue(element, isNil);
                break;
            case XmlExtensionDataKind.StringObjectDictionary:
                ((IDictionary<string, object?>)buffer)[FormatClarkKey(element.Name)] = ToObjectValue(element, isNil);
                break;
            case XmlExtensionDataKind.StringObjectReadOnlyDictionary:
                ((Dictionary<string, object?>)buffer)[FormatClarkKey(element.Name)] = ToObjectValue(element, isNil);
                break;
        }
    }

    internal static XElement ReadXElement(CoreXmlReader reader, out bool isNil) =>
        ReadXElement(reader, currentDepth: 0, maxDepth: 64, out isNil);

    internal static XElement ReadXElement(CoreXmlReader reader, int currentDepth, int maxDepth, out bool isNil)
    {
        const string xsi = "http://www.w3.org/2001/XMLSchema-instance";
        const string xmlns = "http://www.w3.org/2000/xmlns/";
        if (currentDepth >= maxDepth)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {maxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        }

        XElement root = CreateXElementFromCurrentStart(reader, xsi, xmlns, out isNil);
        bool rootEmpty = reader.IsEmptyElement;
        reader.ReadStartElement();
        XmlSerializer.ThrowIfReaderFailed(reader);
        if (rootEmpty)
            return root;

        var stack = new Stack<XElement>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
            {
                XmlSerializer.ThrowIfReaderFailed(reader);
                throw new XmlProcessingException("Unexpected end of XML while reading extension data.");
            }

            if (reader.NodeType == CoreXmlNodeType.EndElement)
            {
                reader.ReadEndElement();
                XmlSerializer.ThrowIfReaderFailed(reader);
                stack.Pop();
                continue;
            }

            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                int nextDepth = currentDepth + stack.Count;
                if (nextDepth >= maxDepth)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {maxDepth}."),
                        XmlProcessingFailureKind.MaxDepthExceeded);
                }

                XElement child = CreateXElementFromCurrentStart(reader, xsi, xmlns, out _);
                stack.Peek().Add(child);
                bool childEmpty = reader.IsEmptyElement;
                reader.ReadStartElement();
                XmlSerializer.ThrowIfReaderFailed(reader);
                if (!childEmpty)
                    stack.Push(child);
                continue;
            }

            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                stack.Peek().Add(reader.Value);
            }

            reader.Read();
            XmlSerializer.ThrowIfReaderFailed(reader);
        }

        return root;
    }

    private static XElement CreateXElementFromCurrentStart(CoreXmlReader reader, string xsi, string xmlns, out bool isNil)
    {
        XName name = reader.NamespaceURI.Length == 0
            ? XName.Get(reader.LocalName)
            : XNamespace.Get(reader.NamespaceURI) + reader.LocalName;
        var elem = new XElement(name);
        isNil = false;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, xmlns, StringComparison.Ordinal))
                    continue;
                if (string.Equals(reader.NamespaceURI, xsi, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                {
                    ReadOnlySpan<char> trimmed = reader.Value.AsSpan().Trim();
                    if (trimmed is "true" or "1")
                        isNil = true;
                    elem.SetAttributeValue(XNamespace.Get(xsi) + "nil", reader.Value);
                    continue;
                }
                XName attrName = reader.NamespaceURI.Length == 0
                    ? XName.Get(reader.LocalName)
                    : XNamespace.Get(reader.NamespaceURI) + reader.LocalName;
                elem.SetAttributeValue(attrName, reader.Value);
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return elem;
    }

    internal static string FormatClarkKey(XName name) =>
        name.NamespaceName.Length == 0 ? name.LocalName : string.Concat("{", name.NamespaceName, "}", name.LocalName);

    internal static (string LocalName, string NamespaceUri) ParseClarkKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length > 0 && key[0] == '{')
        {
            int close = key.IndexOf('}', StringComparison.Ordinal);
            if (close < 0 || close + 1 >= key.Length)
                throw new InvalidOperationException($"Invalid Clark-notation XML extension data key '{key}'.");
            return (key[(close + 1)..], key[1..close]);
        }
        return (key, string.Empty);
    }

    private static string? ToStringValue(XElement element, bool isNil)
    {
        if (isNil && !element.HasElements && element.Value.Length == 0)
            return null;
        return element.HasElements ? element.ToString(SaveOptions.DisableFormatting) : element.Value;
    }

    private static object? ToObjectValue(XElement element, bool isNil)
    {
        if (isNil && !element.HasElements && element.Value.Length == 0)
            return null;
        if (!element.HasElements && !HasNonNamespaceAttributes(element))
            return element.Value;
        return element;
    }

    private static bool HasNonNamespaceAttributes(XElement element)
    {
        foreach (XAttribute attr in element.Attributes())
        {
            if (!attr.IsNamespaceDeclaration)
                return true;
        }
        return false;
    }

    internal void WriteAttributes(CoreXmlWriter writer, object instance, XmlTypeInfo ownerInfo)
    {
        if (Kind != XmlExtensionDataKind.XElementContainer)
            return;
        if (Get(instance) is not XElement container)
            return;
        foreach (XAttribute attr in container.Attributes())
        {
            if (attr.IsNamespaceDeclaration)
                continue;
            string local = attr.Name.LocalName;
            string ns = attr.Name.NamespaceName;
            if (ownerInfo.Lookup.ContainsKey((local, ns, XmlMemberKind.Attribute)))
                throw new InvalidOperationException($"Extension data attribute '{{{ns}}}{local}' collides with a declared XML attribute on '{ownerInfo.Type}'.");
            writer.WriteAttributeString(local, ns, attr.Value);
        }
    }

    internal bool WriteElements(CoreXmlWriter writer, object instance, XmlTypeInfo ownerInfo, XmlSerializerOptions options, int depth, bool layoutContent)
    {
        object? raw = Get(instance);
        if (raw is null)
            return false;

        bool wroteAny = false;
        switch (Kind)
        {
            case XmlExtensionDataKind.XElementContainer:
                foreach (XElement child in ((XElement)raw).Elements())
                {
                    WriteElementChecked(writer, child.Name.LocalName, child.Name.NamespaceName, child, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;

            case XmlExtensionDataKind.XElementList:
            case XmlExtensionDataKind.XElementReadOnlyList:
                foreach (XElement child in (IEnumerable<XElement>)raw)
                {
                    if (child is null) continue;
                    WriteElementChecked(writer, child.Name.LocalName, child.Name.NamespaceName, child, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;

            case XmlExtensionDataKind.ExtensionDataObject:
                if (s_dataContractExtensionData.TryGetValue((ExtensionDataObject)raw, out List<XElement>? dcList))
                {
                    foreach (XElement child in dcList)
                    {
                        if (child is null) continue;
                        WriteElementChecked(writer, child.Name.LocalName, child.Name.NamespaceName, child, ownerInfo, options, depth, layoutContent);
                        wroteAny = true;
                    }
                }
                break;

            case XmlExtensionDataKind.XNameXElementDictionary:
            case XmlExtensionDataKind.XNameXElementReadOnlyDictionary:
                foreach (KeyValuePair<XName, XElement> entry in (IEnumerable<KeyValuePair<XName, XElement>>)raw)
                {
                    WriteElementEntry(writer, entry.Key.LocalName, entry.Key.NamespaceName, entry.Value, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;

            case XmlExtensionDataKind.StringXElementDictionary:
            case XmlExtensionDataKind.StringXElementReadOnlyDictionary:
                foreach (KeyValuePair<string, XElement> entry in (IEnumerable<KeyValuePair<string, XElement>>)raw)
                {
                    var (local, ns) = ParseClarkKey(entry.Key);
                    WriteElementEntry(writer, local, ns, entry.Value, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;

            case XmlExtensionDataKind.StringStringDictionary:
            case XmlExtensionDataKind.StringStringReadOnlyDictionary:
                foreach (KeyValuePair<string, string?> entry in (IEnumerable<KeyValuePair<string, string?>>)raw)
                {
                    var (local, ns) = ParseClarkKey(entry.Key);
                    WriteScalarOrObjectEntry(writer, local, ns, entry.Value, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;

            case XmlExtensionDataKind.StringObjectDictionary:
            case XmlExtensionDataKind.StringObjectReadOnlyDictionary:
                foreach (KeyValuePair<string, object?> entry in (IEnumerable<KeyValuePair<string, object?>>)raw)
                {
                    var (local, ns) = ParseClarkKey(entry.Key);
                    if (entry.Value is XElement xe)
                        WriteElementChecked(writer, local, ns, xe, ownerInfo, options, depth, layoutContent);
                    else
                        WriteScalarOrObjectEntry(writer, local, ns, entry.Value, ownerInfo, options, depth, layoutContent);
                    wroteAny = true;
                }
                break;
        }
        return wroteAny;
    }

    private static void EnsureNoElementCollision(string local, string ns, XmlTypeInfo ownerInfo)
    {
        if (ownerInfo.Lookup.ContainsKey((local, ns, XmlMemberKind.Element)))
            throw new InvalidOperationException($"Extension data element '{{{ns}}}{local}' collides with a declared XML element on '{ownerInfo.Type}'.");
    }

    private static void WriteElementEntry(CoreXmlWriter writer, string local, string ns, XElement? element, XmlTypeInfo ownerInfo, XmlSerializerOptions options, int depth, bool layoutContent)
    {
        if (element is null)
        {
            WriteScalarOrObjectEntry(writer, local, ns, null, ownerInfo, options, depth, layoutContent);
            return;
        }
        WriteElementChecked(writer, local, ns, element, ownerInfo, options, depth, layoutContent);
    }

    private static void WriteElementChecked(CoreXmlWriter writer, string local, string ns, XElement element, XmlTypeInfo ownerInfo, XmlSerializerOptions options, int depth, bool layoutContent)
    {
        EnsureNoElementCollision(local, ns, ownerInfo);
        if (depth >= options.MaxDepth)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."), XmlProcessingFailureKind.MaxDepthExceeded);
        if (layoutContent)
            XmlSerializer.WriteLayoutForExtension(writer, depth, options);
        WriteXElementCore(writer, local, ns, element, options, depth);
    }

    private static void WriteXElementCore(CoreXmlWriter writer, string local, string ns, XElement element, XmlSerializerOptions options, int depth)
    {
        if (depth >= options.MaxDepth)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."), XmlProcessingFailureKind.MaxDepthExceeded);
        writer.WriteStartElement(local, ns);
        foreach (XAttribute attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            writer.WriteAttributeString(attr.Name.LocalName, attr.Name.NamespaceName, attr.Value);
        }
        foreach (XNode node in element.Nodes())
        {
            if (node is XElement child)
                WriteXElementCore(writer, child.Name.LocalName, child.Name.NamespaceName, child, options, depth + 1);
            else if (node is XText text && text.Value.Length > 0)
                writer.WriteString(text.Value);
        }
        writer.WriteEndElement();
    }

    private static void WriteScalarOrObjectEntry(CoreXmlWriter writer, string local, string ns, object? value, XmlTypeInfo ownerInfo, XmlSerializerOptions options, int depth, bool layoutContent)
    {
        EnsureNoElementCollision(local, ns, ownerInfo);
        if (depth >= options.MaxDepth)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."), XmlProcessingFailureKind.MaxDepthExceeded);
        if (layoutContent)
            XmlSerializer.WriteLayoutForExtension(writer, depth, options);
        writer.WriteStartElement(local, ns);
        if (value is null)
        {
            writer.WriteAttributeString("xsi", "nil", "http://www.w3.org/2001/XMLSchema-instance", "true");
        }
        else
        {
            string formatted = value is string s ? s : Scalar.Format(value, value.GetType());
            if (formatted.Length > 0)
                writer.WriteString(formatted);
        }
        writer.WriteEndElement();
    }
}
