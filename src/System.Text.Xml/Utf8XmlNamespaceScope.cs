using System;
using System.Collections.Generic;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

// Frames retain only local declarations, never copies of inherited bindings.
internal sealed class Utf8XmlNamespaceScope
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    // A plain class deliberately retains reference equality/hash identity.
    private sealed class Binding(string uri)
    {
        public string Uri { get; } = uri;
        public int References;
    }
    private sealed record Frame(Dictionary<string, Binding> Bindings, string ElementNamespace);
    private static readonly Binding Empty = new("");
    private static readonly Binding XmlBinding = new(Xml);
    private Dictionary<string, Binding>? activeUris;
    private readonly Stack<Frame> frames = new();
    public string ElementNamespace => frames.Peek().ElementNamespace;
    public static bool IsDeclaration(string qname) => qname == "xmlns" || qname.StartsWith("xmlns:", StringComparison.Ordinal);

    internal static bool InvalidBinding(string prefix, string uri) => prefix == "xmlns" || uri == Xmlns ||
        (prefix == "xml" ? uri != Xml : uri == Xml) || (prefix.Length != 0 && uri.Length == 0);

    public void Push(string elementName, IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        Split(elementName, out string prefix, out _);
        if (prefix == "xmlns") throw new FormatException("Reserved element prefix.");
        var local = new Dictionary<string, Binding>(StringComparer.Ordinal);
        try
        {
            var lexical = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attribute in attributes)
            {
                Split(attribute.Key, out string p, out string name);
                if (!lexical.Add(attribute.Key)) throw new FormatException("Duplicate attribute.");
                if (!IsDeclaration(attribute.Key)) continue;
                string declared = p.Length == 0 ? "" : name;
                string uri = attribute.Value;
                if (InvalidBinding(declared, uri))
                    throw new FormatException("Invalid namespace declaration.");
                Binding binding = Acquire(uri);
                try { local.Add(declared, binding); }
                catch { Release(binding); throw; }
            }
            string elementUri = Resolve(prefix, local).Uri;
            var expanded = new HashSet<(Binding, string)>();
            foreach (var attribute in attributes)
            {
                if (IsDeclaration(attribute.Key)) continue;
                Split(attribute.Key, out string p, out string name);
                Binding binding = p.Length == 0 ? Empty : Resolve(p, local);
                if (!expanded.Add((binding, name))) throw new FormatException("Duplicate expanded attribute.");
            }
            // Publish only after validation; any earlier failure releases every acquisition.
            frames.Push(new Frame(local, elementUri));
        }
        catch
        {
            foreach (Binding binding in local.Values) Release(binding);
            throw;
        }
    }

    public string AttributeNamespace(string qname)
    {
        Split(qname, out string prefix, out _);
        if (IsDeclaration(qname)) return Xmlns;
        return prefix.Length == 0 ? "" : Resolve(prefix, null).Uri;
    }
    public void Pop()
    {
        var local = frames.Pop().Bindings;
        if (local.Count != 0)
            foreach (Binding binding in local.Values) Release(binding);
    }

    private Binding Acquire(string uri)
    {
        if (uri.Length == 0) return Empty;
        if (uri == Xml) return XmlBinding;
        activeUris ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
        if (!activeUris.TryGetValue(uri, out var binding))
        {
            binding = new Binding(uri);
            activeUris.Add(uri, binding);
        }
        binding.References++;
        return binding;
    }

    private void Release(Binding binding)
    {
        if (binding == Empty || binding == XmlBinding) return;
        if (--binding.References == 0)
            activeUris!.Remove(binding.Uri);
    }

    private Binding Resolve(string prefix, Dictionary<string, Binding>? local)
    {
        if (prefix == "xml") return XmlBinding;
        if (local != null && local.TryGetValue(prefix, out Binding? value)) return value;
        foreach (Frame frame in frames)
            if (frame.Bindings.TryGetValue(prefix, out value)) return value;
        if (prefix.Length == 0) return Empty;
        throw new FormatException("Unbound namespace prefix.");
    }

    private static void Split(string qname, out string prefix, out string local)
    {
        int colon = qname.IndexOf(':');
        prefix = colon < 0 ? "" : qname.Substring(0, colon);
        local = colon < 0 ? qname : qname.Substring(colon + 1);
        if ((colon >= 0 && !XmlNameCharacters.IsNCName(prefix)) || !XmlNameCharacters.IsNCName(local))
            throw new FormatException("Invalid QName.");
    }
}
