using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private static Dictionary<string, string>? CaptureWildcardScope(CoreXmlReader reader, ref long? namespaceBudget)
    {
        long remaining = namespaceBudget ?? throw new NotSupportedException(
            "Cannot retain wildcard namespace bindings during structural classifier replay.");
        Dictionary<string, string>? result = null;
        foreach ((string prefix, string uri) in reader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml))
        {
            // The containing typed element owns its default namespace. Copy
            // prefixed aliases once per owner element, including QName-only ones.
            if (prefix.Length == 0 || prefix is "xml" or "xmlns") continue;
            XmlElementNode.Builder.ChargeBinding(ref remaining, prefix.Length, uri.Length);
            (result ??= new Dictionary<string, string>(StringComparer.Ordinal)).Add(prefix, uri);
        }
        namespaceBudget = remaining;
        return result;
    }

    // Attach only namespace bindings whose prefix actually appears as a QName prefix token ("prefix:")
    // in the attribute value, avoiding invisible unrelated-prefix poisoning when attributes are moved.
    private static Dictionary<string, string>? ExtractReferencedAttributeBindings(string value, Dictionary<string, string>? ownerScope)
    {
        if (ownerScope is null || ownerScope.Count == 0 || !value.Contains(':', StringComparison.Ordinal))
            return null;
        Dictionary<string, string>? referenced = null;
        foreach ((string prefix, string uri) in ownerScope)
        {
            if (ContainsQNamePrefixToken(value, prefix))
                (referenced ??= new Dictionary<string, string>(StringComparer.Ordinal)).Add(prefix, uri);
        }
        return referenced;
    }

    internal static bool ContainsQNamePrefixToken(string value, string prefix)
    {
        int pLen = prefix.Length;
        if (pLen == 0 || value.Length <= pLen) return false;
        ReadOnlySpan<char> span = value.AsSpan();
        int searchStart = 0;
        while (searchStart < span.Length)
        {
            int colon = span[searchStart..].IndexOf(':');
            if (colon < 0) return false;
            int absColon = searchStart + colon;
            if (absColon + 1 < span.Length && absColon >= pLen &&
                span.Slice(absColon - pLen, pLen).SequenceEqual(prefix.AsSpan()) &&
                (absColon - pLen == 0 ||
                    (!char.IsLowSurrogate(span[absColon - pLen - 1]) &&
                     !Internal.XmlNameCharacters.IsCharacter(span[absColon - pLen - 1]))) &&
                IsNcNameStartAt(span, absColon + 1))
            {
                return true;
            }
            searchStart = absColon + 1;
        }
        return false;

        static bool IsNcNameStartAt(ReadOnlySpan<char> s, int index)
        {
            char ch = s[index];
            if (ch == ':') return false;
            if (char.IsHighSurrogate(ch))
            {
                if (index + 1 >= s.Length || !char.IsLowSurrogate(s[index + 1])) return false;
                return Internal.XmlNameCharacters.IsStart(char.ConvertToUtf32(ch, s[index + 1]));
            }
            if (char.IsLowSurrogate(ch)) return false;
            return Internal.XmlNameCharacters.IsStart(ch);
        }
    }

    internal static bool IsReservedWildcardAttribute(string local, string ns, XmlSerializerOptions options)
    {
        if (string.Equals(ns, Xsi, StringComparison.Ordinal) && local is "type" or "nil")
            return true;
        if (IsReferenceAttribute(local, ns, options) ||
            (string.Equals(ns, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal) &&
             local is ReferenceIdLocalName or ReferenceRefLocalName) ||
            (string.Equals(ns, XmlReferenceHandler.DataContractReferenceNamespace, StringComparison.Ordinal) &&
             local is "Id" or "Ref"))
            return true;
        if (string.Equals(ns, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal) &&
            string.Equals(local, "type", StringComparison.Ordinal))
            return true;
        if (options.TypeDiscriminatorAttribute is { } custom &&
            string.Equals(ns, custom.Namespace, StringComparison.Ordinal) &&
            string.Equals(local, custom.Name, StringComparison.Ordinal))
            return true;
        return false;
    }

    private static void CheckWildcardAttribute(string local, string ns, XmlSerializerOptions options)
    {
        if (IsReservedWildcardAttribute(local, ns, options))
            throw new InvalidOperationException("Serializer metadata cannot be supplied by an XML wildcard attribute.");
    }

    // Reserve non-conflicting wildcard attribute prefixes (such as p1 used in QName values or prefixed wildcards)
    // before declared namespaced attributes ask CoreUtf8XmlWriter to auto-generate p1/p2 prefixes.
    private static void PredeclareWildcardAttributeNamespaces(CoreXmlWriter writer, object owner, XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (writer is not CoreUtf8XmlWriter coreWriter) return;
        if ((info.UnmappedMemberHandling ?? options.UnmappedMemberHandling) == XmlUnmappedMemberHandling.Disallow)
            return;
        if (info.Wildcards?.GetAttributes?.Invoke(owner) is not { Count: > 0 } attributes) return;

        List<(string Prefix, string Uri)>? pending = null;
        for (int i = 0; i < attributes.Count; i++)
        {
            XmlAttributeNode? attr = attributes[i];
            if (attr is null) return;
            if (attr.Bindings is { } scope)
            {
                foreach ((string p, string u) in scope)
                {
                    if (!TryRecordPending(ref pending, p, u)) return;
                }
            }
            if (attr.Prefix.Length != 0 && !string.Equals(attr.Prefix, "xml", StringComparison.Ordinal))
            {
                if (!TryRecordPending(ref pending, attr.Prefix, attr.NamespaceUri)) return;
            }
        }

        if (pending is null) return;
        for (int i = 0; i < pending.Count; i++)
        {
            (string prefix, string uri) = pending[i];
            if (coreWriter.HasCurrentElementPrefixBinding(prefix, out _))
                continue;
            writer.WriteAttributeString("xmlns", prefix, Xmlns, uri);
        }

        static bool TryRecordPending(ref List<(string Prefix, string Uri)>? list, string prefix, string uri)
        {
            if (prefix.Length == 0 || string.Equals(prefix, "xml", StringComparison.Ordinal)) return true;
            if (list is not null)
            {
                for (int j = 0; j < list.Count; j++)
                {
                    if (string.Equals(list[j].Prefix, prefix, StringComparison.Ordinal))
                        return string.Equals(list[j].Uri, uri, StringComparison.Ordinal);
                }
            }
            (list ??= new List<(string, string)>(4)).Add((prefix, uri));
            return true;
        }
    }

    private static void WriteWildcardAttributes(CoreXmlWriter writer, object owner, XmlTypeInfo info, XmlSerializerOptions options)
    {
        if ((info.UnmappedMemberHandling ?? options.UnmappedMemberHandling) == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException("XML wildcards cannot be combined with Disallow.");
        if (info.Wildcards?.GetAttributes?.Invoke(owner) is not { Count: > 0 } attributes) return;
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;

        int count = attributes.Count;
        // Small-N linear scan avoids allocating HashSet/Dictionary on typical 1-8 wildcard attributes.
        HashSet<(string Local, string Ns)>? largeNames = count > 8 ? new HashSet<(string, string)>(count) : null;
        List<(string Prefix, string Uri, bool RequiredByValue)>? smallBindings = null;
        Dictionary<string, (string Uri, bool RequiredByValue)>? largeBindings = null;

        for (int i = 0; i < count; i++)
        {
            XmlAttributeNode? attribute = attributes[i];
            if (attribute is null) throw new InvalidOperationException("A wildcard attribute cannot be null.");
            CheckWildcardAttribute(attribute.LocalName, attribute.NamespaceUri, options);
            if (lookup.ContainsKey((attribute.LocalName, attribute.NamespaceUri, XmlMemberKind.Attribute)))
                throw new InvalidOperationException("A wildcard attribute duplicates a declared or previously written name.");

            if (largeNames is not null)
            {
                if (!largeNames.Add((attribute.LocalName, attribute.NamespaceUri)))
                    throw new InvalidOperationException("A wildcard attribute duplicates a declared or previously written name.");
            }
            else
            {
                for (int j = 0; j < i; j++)
                {
                    XmlAttributeNode prev = attributes[j];
                    if (string.Equals(prev.LocalName, attribute.LocalName, StringComparison.Ordinal) &&
                        string.Equals(prev.NamespaceUri, attribute.NamespaceUri, StringComparison.Ordinal))
                        throw new InvalidOperationException("A wildcard attribute duplicates a declared or previously written name.");
                }
            }

            if (attribute.Bindings is { } scope)
            {
                foreach ((string prefix, string uri) in scope)
                    Bind(prefix, uri, requiredByValue: true, ref smallBindings, ref largeBindings);
            }
            if (attribute.Prefix.Length != 0 && !string.Equals(attribute.Prefix, "xml", StringComparison.Ordinal))
                Bind(attribute.Prefix, attribute.NamespaceUri, requiredByValue: false, ref smallBindings, ref largeBindings);
        }

        var coreWriter = writer as CoreUtf8XmlWriter;
        if (largeBindings is not null)
        {
            foreach ((string prefix, (string uri, bool requiredByValue)) in largeBindings)
                EmitNamespaceBinding(writer, coreWriter, prefix, uri, requiredByValue);
        }
        else if (smallBindings is not null)
        {
            for (int i = 0; i < smallBindings.Count; i++)
            {
                (string prefix, string uri, bool requiredByValue) = smallBindings[i];
                EmitNamespaceBinding(writer, coreWriter, prefix, uri, requiredByValue);
            }
        }

        for (int i = 0; i < count; i++)
        {
            XmlAttributeNode attribute = attributes[i];
            if (attribute.Prefix.Length != 0 && !string.Equals(attribute.Prefix, "xml", StringComparison.Ordinal) &&
                coreWriter is not null && coreWriter.HasCurrentElementPrefixConflict(attribute.Prefix, attribute.NamespaceUri))
            {
                // Root element or declared attribute already bound this prefix to another URI:
                // let the writer assign a fresh non-colliding prefix instead of crashing.
                writer.WriteAttributeString(null, attribute.LocalName, attribute.NamespaceUri, attribute.Value);
            }
            else
            {
                attribute.WriteTo(writer);
            }
        }

        static void EmitNamespaceBinding(CoreXmlWriter writer, CoreUtf8XmlWriter? coreWriter, string prefix, string uri, bool requiredByValue)
        {
            if (coreWriter is not null && coreWriter.HasCurrentElementPrefixBinding(prefix, out string? existingUri))
            {
                if (string.Equals(existingUri, uri, StringComparison.Ordinal)) return;
                if (requiredByValue)
                    throw new InvalidOperationException("Conflicting wildcard namespace bindings.");
                return;
            }
            writer.WriteAttributeString("xmlns", prefix, Xmlns, uri);
        }

        static void Bind(string prefix, string uri, bool requiredByValue,
            ref List<(string Prefix, string Uri, bool RequiredByValue)>? small,
            ref Dictionary<string, (string Uri, bool RequiredByValue)>? large)
        {
            if (prefix.Length == 0 || string.Equals(prefix, "xml", StringComparison.Ordinal)) return;
            if (large is not null)
            {
                if (large.TryGetValue(prefix, out var existing))
                {
                    if (!string.Equals(existing.Uri, uri, StringComparison.Ordinal))
                        throw new InvalidOperationException("Conflicting wildcard namespace bindings.");
                    if (requiredByValue && !existing.RequiredByValue)
                        large[prefix] = (existing.Uri, true);
                }
                else
                {
                    large.Add(prefix, (uri, requiredByValue));
                }
                return;
            }
            if (small is not null)
            {
                for (int j = 0; j < small.Count; j++)
                {
                    if (string.Equals(small[j].Prefix, prefix, StringComparison.Ordinal))
                    {
                        if (!string.Equals(small[j].Uri, uri, StringComparison.Ordinal))
                            throw new InvalidOperationException("Conflicting wildcard namespace bindings.");
                        if (requiredByValue && !small[j].RequiredByValue)
                            small[j] = (prefix, uri, true);
                        return;
                    }
                }
                if (small.Count >= 8)
                {
                    large = new Dictionary<string, (string, bool)>(small.Count + 4, StringComparer.Ordinal);
                    for (int j = 0; j < small.Count; j++) large.Add(small[j].Prefix, (small[j].Uri, small[j].RequiredByValue));
                    large.Add(prefix, (uri, requiredByValue));
                    small = null;
                    return;
                }
            }
            (small ??= new List<(string, string, bool)>(4)).Add((prefix, uri, requiredByValue));
        }
    }

    private static XmlElementNode StartWildcardElement(CoreXmlWriter writer, XmlElementNode element,
        XmlWildcardElementBucket bucket, XmlTypeInfo info, XmlSerializerOptions options, int depth, bool layout)
    {
        if (element is null) throw new InvalidOperationException("A wildcard element cannot be null.");
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
        if (lookup.ContainsKey((element.LocalName, element.NamespaceUri, XmlMemberKind.Element)))
            throw new InvalidOperationException("A wildcard element duplicates a declared member.");
        if (!bucket.IsCatchAll && !bucket.MatchesElement(element.LocalName, element.NamespaceUri, options.PropertyNameCaseInsensitive))
            throw new InvalidOperationException($"Wildcard element '{{{element.NamespaceUri}}}{element.LocalName}' does not match its filtered [XmlAnyElement] bucket.");
        if (layout) WriteLayout(writer, depth, options);
        return element.WriteStart(writer, element.LocalName, element.NamespaceUri, depth, options);
    }
}
