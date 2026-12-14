using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private static Dictionary<string, string> CaptureWildcardScope(CoreXmlReader reader, ref long? namespaceBudget)
    {
        long remaining = namespaceBudget ?? throw new NotSupportedException(
            "Cannot retain wildcard namespace bindings during structural classifier replay.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string prefix, string uri) in reader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml))
        {
            // The containing typed element owns its default namespace. Copy
            // prefixed aliases once per wildcard list, including QName-only ones.
            if (prefix.Length == 0 || prefix is "xml" or "xmlns") continue;
            XmlElementNode.Builder.ChargeBinding(ref remaining, prefix.Length, uri.Length);
            result.Add(prefix, uri);
        }
        namespaceBudget = remaining;
        return result;
    }

    private static void CheckWildcardAttribute(string local, string ns)
    {
        if ((string.Equals(ns, Xsi, StringComparison.Ordinal) && local is "type" or "nil") ||
            (string.Equals(ns, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal) &&
             string.Equals(local, "type", StringComparison.Ordinal)))
            throw new InvalidOperationException("Serializer metadata cannot be supplied by an XML wildcard attribute.");
    }

    private static void WriteWildcardAttributes(CoreXmlWriter writer, object owner, XmlTypeInfo info, XmlSerializerOptions options)
    {
        if ((info.UnmappedMemberHandling ?? options.UnmappedMemberHandling) == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException("XML wildcards cannot be combined with Disallow.");
        if (info.Wildcards?.GetAttributes?.Invoke(owner) is not { Count: > 0 } attributes) return;
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
        var names = new HashSet<(string Local, string Ns)>();
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        var scopes = new HashSet<Dictionary<string, string>>(ReferenceEqualityComparer.Instance);
        foreach (XmlAttributeNode attribute in attributes)
        {
            if (attribute is null) throw new InvalidOperationException("A wildcard attribute cannot be null.");
            CheckWildcardAttribute(attribute.LocalName, attribute.NamespaceUri);
            if (lookup.ContainsKey((attribute.LocalName, attribute.NamespaceUri, XmlMemberKind.Attribute)) ||
                !names.Add((attribute.LocalName, attribute.NamespaceUri)))
                throw new InvalidOperationException("A wildcard attribute duplicates a declared or previously written name.");
            if (attribute.Bindings is { } scope && scopes.Add(scope))
                foreach ((string prefix, string uri) in scope)
                    Bind(prefix, uri);
            if (attribute.Prefix.Length != 0 && attribute.Prefix is not "xml")
                Bind(attribute.Prefix, attribute.NamespaceUri);
        }
        foreach ((string prefix, string uri) in bindings)
            writer.WriteAttributeString("xmlns", prefix, Xmlns, uri);
        foreach (XmlAttributeNode attribute in attributes)
            attribute.WriteTo(writer);

        void Bind(string prefix, string uri)
        {
            if (!bindings.TryAdd(prefix, uri) && !string.Equals(bindings[prefix], uri, StringComparison.Ordinal))
                throw new InvalidOperationException("Conflicting wildcard namespace bindings.");
        }
    }

    private static XmlElementNode StartWildcardElement(CoreXmlWriter writer, XmlElementNode element,
        XmlTypeInfo info, XmlSerializerOptions options, int depth, bool layout)
    {
        if (element is null) throw new InvalidOperationException("A wildcard element cannot be null.");
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
        if (lookup.ContainsKey((element.LocalName, element.NamespaceUri, XmlMemberKind.Element)))
            throw new InvalidOperationException("A wildcard element duplicates a declared member.");
        if (layout) WriteLayout(writer, depth, options);
        return element.WriteStart(writer, element.LocalName, element.NamespaceUri, depth, options);
    }
}
