using System.Globalization;
using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private static string? SelectStartElementPrefix(
        string elementNamespace,
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs)
    {
        if (elementNamespace.Length == 0) return null;

        if (instanceNs is not null)
        {
            for (int i = 0; i < instanceNs.Count; i++)
            {
                if (string.Equals(instanceNs[i].Value, elementNamespace, StringComparison.Ordinal))
                    return instanceNs[i].Key;
            }
        }

        if (overrideNs is { Count: > 0 } && overrideNs.TryGetPrefix(elementNamespace, out string? overridePrefix))
        {
            if (!ContainsPrefix(instanceNs, overridePrefix))
                return overridePrefix;
        }

        if (optionsNs is { Count: > 0 } && optionsNs.TryGetPrefix(elementNamespace, out string? optionsPrefix))
        {
            if (!ContainsPrefix(instanceNs, optionsPrefix) &&
                (overrideNs is null || !overrideNs.TryGetNamespace(optionsPrefix, out _)))
            {
                return optionsPrefix;
            }
        }

        return null;
    }

    private static void WriteHoistedNamespaces(
        CoreXmlWriter writer,
        string elementNamespace,
        string? chosenElementPrefix,
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs,
        bool omitStartEndElement)
    {
        if (optionsNs is null && overrideNs is null && instanceNs is null) return;

        var coreUtf8 = writer as CoreUtf8XmlWriter;

        if (optionsNs is { Count: > 0 })
        {
            ReadOnlySpan<KeyValuePair<string, string>> entries = optionsNs.AsSpan();
            for (int i = 0; i < entries.Length; i++)
            {
                string prefix = entries[i].Key;
                if (ContainsPrefix(instanceNs, prefix)) continue;
                if (overrideNs is not null && overrideNs.TryGetNamespace(prefix, out _)) continue;
                WriteHoistedBinding(writer, coreUtf8, elementNamespace, chosenElementPrefix, prefix, entries[i].Value, omitStartEndElement);
            }
        }

        if (overrideNs is { Count: > 0 })
        {
            ReadOnlySpan<KeyValuePair<string, string>> entries = overrideNs.AsSpan();
            for (int i = 0; i < entries.Length; i++)
            {
                string prefix = entries[i].Key;
                if (ContainsPrefix(instanceNs, prefix)) continue;
                WriteHoistedBinding(writer, coreUtf8, elementNamespace, chosenElementPrefix, prefix, entries[i].Value, omitStartEndElement);
            }
        }

        if (instanceNs is not null)
        {
            for (int i = 0; i < instanceNs.Count; i++)
            {
                WriteHoistedBinding(writer, coreUtf8, elementNamespace, chosenElementPrefix, instanceNs[i].Key, instanceNs[i].Value, omitStartEndElement);
            }
        }
    }

    private static void WriteHoistedBinding(
        CoreXmlWriter writer,
        CoreUtf8XmlWriter? coreUtf8,
        string elementNamespace,
        string? chosenElementPrefix,
        string prefix,
        string uri,
        bool omitStartEndElement)
    {
        if (coreUtf8 is not null)
        {
            if (coreUtf8.TryLookupActiveNamespace(prefix, out string? existingUri) &&
                string.Equals(existingUri, uri, StringComparison.Ordinal))
            {
                return;
            }
        }
        else if (prefix.Length == 0 && uri.Length == 0)
        {
            if (string.Equals(writer.LookupPrefix(string.Empty), string.Empty, StringComparison.Ordinal))
                return;
        }
        else if (string.Equals(writer.LookupPrefix(uri), prefix, StringComparison.Ordinal))
        {
            return;
        }

        if (!omitStartEndElement && prefix.Length == 0 && string.IsNullOrEmpty(chosenElementPrefix) &&
            !string.Equals(elementNamespace, uri, StringComparison.Ordinal))
        {
            ThrowHelper.ThrowArgumentException(
                $"Default namespace declaration '{uri}' conflicts with unprefixed element namespace '{elementNamespace}'.",
                nameof(prefix));
        }

        if (prefix.Length == 0)
            writer.WriteAttributeString(null, "xmlns", Xmlns, uri);
        else
            writer.WriteAttributeString("xmlns", prefix, Xmlns, uri);
    }

    private static bool ContainsPrefix(List<KeyValuePair<string, string>>? list, string prefix)
    {
        if (list is null) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Key, prefix, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static List<KeyValuePair<string, string>>? ResolveInstanceNamespaces(
        object? value,
        Type actualType,
        XmlSerializerOptions options,
        HashSet<object>? active,
        XmlTypeInfo? rootInfo,
        XmlConverter? resolvedConverter,
        bool isScalar)
    {
        if (value is null || resolvedConverter is not null || isScalar || actualType == typeof(object))
            return null;
        if (value.GetType() != actualType)
            return null;
        if (active is not null && active.Contains(value))
            return null;
        if (options.GetCollection(actualType).ItemType is not null)
            return null;
        XmlTypeInfo info = rootInfo is not null && rootInfo.Type == actualType ? rootInfo : options.GetTypeInfoCore(actualType);
        info = info.PolymorphicBase ?? info;
        if (info.NamespaceDeclarations is null)
            return null;
        return info.NamespaceDeclarations.ExtractBindings(value, options.XmlEdition);
    }

    private static void UnpackQualifiedName(object value, Type expectedType, out string localName, out string ns, out bool isEmpty)
    {
        if (value is XmlQualifiedName qname)
        {
            localName = qname.Name;
            ns = qname.Namespace;
            isEmpty = qname.IsEmpty;
            return;
        }
        if (value is XmlExpandedName expanded)
        {
            localName = expanded.Name;
            ns = expanded.Namespace;
            isEmpty = expanded.IsEmpty;
            return;
        }
        ThrowHelper.ThrowValueNotAssignable(expectedType);
        localName = string.Empty;
        ns = string.Empty;
        isEmpty = true;
    }

    private static void ValidateQualifiedNameForWrite(string localName, string ns, XmlSerializerOptions options)
    {
        if (localName.Length == 0)
        {
            ThrowHelper.ThrowArgumentException("A qualified name with a non-empty namespace must have a non-empty local name.", nameof(localName));
        }
        if (!XmlName.IsValidNCName(localName, options.XmlEdition))
        {
            ThrowHelper.ThrowArgumentException($"'{localName}' is not a valid XML NCName.", nameof(localName));
        }
        if (string.Equals(ns, Xmlns, StringComparison.Ordinal))
        {
            ThrowHelper.ThrowArgumentException("The reserved xmlns namespace URI cannot qualify an XML qualified name.", nameof(ns));
        }
        if (ns.Length != 0)
        {
            XmlSerializerNamespaces.ValidateXmlCharacters(ns, nameof(ns));
        }
    }

    private static void EnsureQualifiedNamePrefixBound(
        CoreXmlWriter writer,
        string ns,
        ref int syntheticPrefixIndex,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        if (ns.Length == 0) return;
        if (writer.LookupPrefix(ns) is not null) return;

        var coreUtf8 = writer as CoreUtf8XmlWriter;
        while (true)
        {
            syntheticPrefixIndex = checked(syntheticPrefixIndex + 1);
            string candidate = "q" + syntheticPrefixIndex.ToString(CultureInfo.InvariantCulture);
            if (coreUtf8 is not null)
            {
                if (coreUtf8.TryLookupActiveNamespace(candidate, out _))
                    continue;
            }
            else
            {
                if (ContainsPrefix(instanceNs, candidate) ||
                    (overrideNs is not null && overrideNs.TryGetNamespace(candidate, out _)) ||
                    (optionsNs is not null && optionsNs.TryGetNamespace(candidate, out _)))
                {
                    continue;
                }
            }
            writer.WriteAttributeString("xmlns", candidate, Xmlns, ns);
            return;
        }
    }

    private static void WriteQualifiedNameElementContent(CoreXmlWriter writer, object value, Type expectedType, XmlSerializerOptions options)
    {
        UnpackQualifiedName(value, expectedType, out string localName, out string ns, out bool isEmpty);
        if (isEmpty) return;
        ValidateQualifiedNameForWrite(localName, ns, options);
        int syntheticPrefixIndex = 0;
        EnsureQualifiedNamePrefixBound(writer, ns, ref syntheticPrefixIndex, options.FrozenNamespaces);
        writer.WriteQualifiedName(localName, ns);
    }

    private static void WriteQualifiedNameText(
        CoreXmlWriter writer,
        object value,
        Type expectedType,
        XmlSerializerOptions options,
        ref int syntheticPrefixIndex,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        UnpackQualifiedName(value, expectedType, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            writer.WriteString(string.Empty);
            return;
        }
        ValidateQualifiedNameForWrite(localName, ns, options);
        EnsureQualifiedNamePrefixBound(writer, ns, ref syntheticPrefixIndex, optionsNs, overrideNs, instanceNs);
        writer.WriteQualifiedName(localName, ns);
    }

    private static void WriteQualifiedNameAttribute(
        CoreXmlWriter writer,
        string? attrPrefix,
        string attrLocalName,
        string? attrNs,
        object value,
        Type expectedType,
        XmlSerializerOptions options,
        ref int syntheticPrefixIndex,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        UnpackQualifiedName(value, expectedType, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            writer.WriteAttributeString(attrPrefix, attrLocalName, attrNs, string.Empty);
            return;
        }
        ValidateQualifiedNameForWrite(localName, ns, options);
        EnsureQualifiedNamePrefixBound(writer, ns, ref syntheticPrefixIndex, optionsNs, overrideNs, instanceNs);
        writer.WriteStartAttribute(attrPrefix, attrLocalName, attrNs);
        writer.WriteQualifiedName(localName, ns);
        writer.WriteEndAttribute();
    }

    private static object ParseQualifiedName(
        string lexical,
        Type targetType,
        CoreXmlReader reader,
        XmlSerializerOptions options)
    {
        if (!TrySplitQualifiedName(lexical, options.XmlEdition, out bool isEmpty, out string? prefix, out string local, out string? error))
        {
            ThrowError(reader, error!);
        }
        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (isEmpty)
        {
            return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : XmlQualifiedName.Empty;
        }
        string ns;
        if (prefix is not null)
        {
            string? resolved = reader.LookupNamespace(prefix);
            if (string.IsNullOrEmpty(resolved))
            {
                ThrowError(reader, $"Undeclared XML namespace prefix '{prefix}' in qualified name '{prefix}:{local}'.");
            }
            ns = resolved!;
        }
        else
        {
            ns = reader.LookupNamespace(string.Empty) ?? string.Empty;
        }
        return actualType == typeof(XmlExpandedName)
            ? new XmlExpandedName(local, ns)
            : new XmlQualifiedName(local, ns);
    }

    private static bool TrySplitQualifiedName(
        string lexical,
        Xml10Edition edition,
        out bool isEmpty,
        out string? prefix,
        out string local,
        out string? error)
    {
        ReadOnlySpan<char> trimmed = lexical.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
        {
            isEmpty = true;
            prefix = null;
            local = string.Empty;
            error = null;
            return true;
        }

        isEmpty = false;
        int colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            ReadOnlySpan<char> prefixSpan = trimmed[..colon];
            ReadOnlySpan<char> localSpan = trimmed[(colon + 1)..];
            if (!XmlName.IsValidNCName(prefixSpan, edition) ||
                !XmlName.IsValidNCName(localSpan, edition))
            {
                prefix = null;
                local = string.Empty;
                error = $"'{trimmed}' is not a valid XML qualified name.";
                return false;
            }
            prefix = prefixSpan.ToString();
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            {
                local = string.Empty;
                error = "The reserved 'xmlns' prefix cannot be used in an XML qualified name.";
                return false;
            }
            local = localSpan.ToString();
            error = null;
            return true;
        }

        if (!XmlName.IsValidNCName(trimmed, edition))
        {
            prefix = null;
            local = string.Empty;
            error = $"'{trimmed}' is not a valid XML qualified name.";
            return false;
        }
        prefix = null;
        local = trimmed.Length == lexical.Length ? lexical : trimmed.ToString();
        error = null;
        return true;
    }

    private static object ReadQualifiedNameElement(CoreXmlReader reader, Type targetType, XmlSerializerOptions options)
    {
        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (reader.IsEmptyElement)
        {
            reader.ReadStartElement();
            ThrowIfReaderFailed(reader);
            return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : XmlQualifiedName.Empty;
        }

        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);
        string? single = null;
        StringBuilder? combined = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            ThrowIfReaderFailed(reader);
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string chunk = reader.Value;
                if (single is null) single = chunk;
                else (combined ??= new StringBuilder(single)).Append(chunk);
            }
            else if (reader.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction))
            {
                ThrowError(reader, "A scalar element cannot contain child elements.");
            }
            if (!reader.Read())
            {
                ThrowIfReaderFailed(reader);
                ThrowError(reader, "Unexpected end of XML.");
            }
            ThrowIfReaderFailed(reader);
        }
        // Resolve the QName while positioned on EndElement so local xmlns:* declarations remain in scope.
        string text = combined?.ToString() ?? single ?? string.Empty;
        object parsed = ParseQualifiedName(text, targetType, reader, options);
        reader.ReadEndElement();
        ThrowIfReaderFailed(reader);
        return parsed;
    }
}
