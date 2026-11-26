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
    private readonly record struct Change(string Prefix, Binding Binding, Binding? Previous);
    private readonly record struct Frame(List<Change>? Undo, string ElementNamespace);
    private static readonly Binding Empty = new("");
    private static readonly Binding XmlBinding = new(Xml);
    private Dictionary<string, Binding>? activeUris;
    private Dictionary<string, Binding>? activePrefixes;
    private readonly Stack<Frame> frames = new();
    public string ElementNamespace => frames.Peek().ElementNamespace;
    public static bool IsDeclaration(string qname) => qname == "xmlns" || qname.StartsWith("xmlns:", StringComparison.Ordinal);

    internal static bool InvalidBinding(string prefix, string uri) => prefix == "xmlns" || uri == Xmlns ||
        (prefix == "xml" ? uri != Xml : uri == Xml) || (prefix.Length != 0 && uri.Length == 0);

    public void Push(string elementName, IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        Split(elementName, out string prefix, out _);
        if (prefix == "xmlns") throw new FormatException("Reserved element prefix.");
        if (attributes.Count == 0)
        {
            frames.Push(new Frame(null, Resolve(prefix).Uri));
            return;
        }
        List<Change>? undo = null;
        try
        {
            var lexical = attributes.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
            bool hasPrefixedAttributes = false;
            for (int i = 0; i < attributes.Count; i++)
            {
                var attribute = attributes[i];
                Split(attribute.Key, out string p, out string name);
                if (lexical != null && !lexical.Add(attribute.Key)) throw new FormatException("Duplicate attribute.");
                if (!IsDeclaration(attribute.Key))
                {
                    hasPrefixedAttributes |= p.Length != 0;
                    continue;
                }
                string declared = p.Length == 0 ? "" : name;
                string uri = attribute.Value;
                if (InvalidBinding(declared, uri))
                    throw new FormatException("Invalid namespace declaration.");
                activePrefixes ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
                undo ??= new List<Change>();
                activePrefixes.TryGetValue(declared, out Binding? previous);
                Binding binding = Acquire(uri);
                try { undo.Add(new Change(declared, binding, previous)); }
                catch { Release(binding); throw; }
                activePrefixes[declared] = binding;
            }
            string elementUri = Resolve(prefix).Uri;
            if (hasPrefixedAttributes)
            {
                HashSet<(Binding, string)>? expanded = null;
                for (int i = 0; i < attributes.Count; i++)
                {
                    var attribute = attributes[i];
                    if (IsDeclaration(attribute.Key) || attribute.Key.IndexOf(':') < 0) continue;
                    Split(attribute.Key, out string p, out string name);
                    Binding binding = Resolve(p);
                    // Unprefixed duplicates are lexical; ordinary prefixes cannot bind Empty.
                    if (attributes.Count > 1 && !(expanded ??= new HashSet<(Binding, string)>()).Add((binding, name)))
                        throw new FormatException("Duplicate expanded attribute.");
                }
            }
            // Publish only after validation; any earlier failure releases every acquisition.
            frames.Push(new Frame(undo, elementUri));
        }
        catch
        {
            Restore(undo);
            throw;
        }
    }

    public string AttributeNamespace(string qname)
    {
        Split(qname, out string prefix, out _);
        if (IsDeclaration(qname)) return Xmlns;
        return prefix.Length == 0 ? "" : Resolve(prefix).Uri;
    }
    public void Pop()
    {
        Restore(frames.Pop().Undo);
    }

    private void Restore(List<Change>? undo)
    {
        if (undo == null) return;
        for (int i = undo.Count - 1; i >= 0; i--)
        {
            Change change = undo[i];
            if (change.Previous == null) activePrefixes!.Remove(change.Prefix);
            else activePrefixes![change.Prefix] = change.Previous;
            Release(change.Binding);
        }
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

    private Binding Resolve(string prefix)
    {
        if (prefix == "xml") return XmlBinding;
        if (activePrefixes != null && activePrefixes.TryGetValue(prefix, out Binding? value)) return value;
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
