namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private sealed partial class StreamingDeserializer
    {
        // Runs after the ordinary start-tag validation and namespace push.
        // The tag scratch buffer can be reused as soon as this method returns.
        private void AppendCapturedStart(Nodes.XmlElementNode.Builder builder, bool root)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            ReadOnlySpan<byte> prefix = scratch.Slice(_pendingPrefixOff, _pendingPrefixLen);
            Dictionary<string, string>? scope = null;
            if (root)
            {
                // Walk innermost first. Charge only effective bindings, before
                // decoding a potentially long inherited URI for each sibling.
                scope = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = _nsBindings.Count - 1; i >= 0; i--)
                {
                    (byte[] name, byte[] uri) = _nsBindings[i];
                    string key = Encoding.UTF8.GetString(name);
                    if (string.Equals(key, "xml", StringComparison.Ordinal) || scope.ContainsKey(key)) continue;
                    if (uri.Length != 0)
                        Nodes.XmlElementNode.Builder.ChargeBinding(ref _namespaceBudget, key.Length, Encoding.UTF8.GetCharCount(uri));
                    scope.Add(key, builder.DecodeUri(uri));
                }
            }

            builder.Start(Encoding.UTF8.GetString(prefix),
                Encoding.UTF8.GetString(scratch.Slice(_pendingLocalOff, _pendingLocalLen)),
                builder.DecodeUri(ResolveElementNamespaceUtf8(prefix)));
            if (scope is not null) builder.RootBindings(scope);

            foreach (PendingAttrSlice attr in _pendingAttrs)
            {
                ReadOnlySpan<byte> local = scratch.Slice(attr.LocalOff, attr.LocalLen);
                if (attr.IsXmlns)
                {
                    if (!root)
                    {
                        ReadOnlySpan<byte> declared = attr.PrefixLen == 0 ? default : local;
                        builder.Declaration(Encoding.UTF8.GetString(declared),
                            builder.DecodeUri(ResolveElementNamespaceUtf8(declared)));
                    }
                    continue;
                }

                ReadOnlySpan<byte> attrPrefix = scratch.Slice(attr.PrefixOff, attr.PrefixLen);
                builder.Attribute(Encoding.UTF8.GetString(attrPrefix), Encoding.UTF8.GetString(local),
                    builder.DecodeUri(ResolveAttributeNamespaceUtf8(attrPrefix)),
                    Encoding.UTF8.GetString(scratch.Slice(attr.ValOff, attr.ValLen)));
            }
        }
    }
}
