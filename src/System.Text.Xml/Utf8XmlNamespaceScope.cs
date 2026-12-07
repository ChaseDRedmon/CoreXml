using System;
using System.Collections.Generic;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

// Frames retain only local declarations, never copies of inherited bindings.
internal sealed class Utf8XmlNamespaceScope
{
    private readonly bool fourthEdition;
    internal Utf8XmlNamespaceScope(bool fourthEdition = false) => this.fourthEdition = fourthEdition;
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

    // Raw admission observes the actual effective scope, not the adapter's binding history.
    internal int RawBindingCount => (activePrefixes?.Count ?? 0) +
        (activePrefixes?.ContainsKey("") == true ? 0 : 1) +
        (activePrefixes?.ContainsKey("xml") == true ? 0 : 1);

    internal IEnumerable<KeyValuePair<string, string>> RawBindings()
    {
        if (activePrefixes is not null)
            foreach (var binding in activePrefixes)
                yield return new(binding.Key, binding.Value.Uri);
        if (activePrefixes?.ContainsKey("") != true) yield return new("", "");
        if (activePrefixes?.ContainsKey("xml") != true) yield return new("xml", Xml);
    }
    public static bool IsDeclaration(string qname) => qname == "xmlns" || qname.StartsWith("xmlns:", StringComparison.Ordinal);

    internal static bool InvalidBinding(string prefix, string uri) => prefix == "xmlns" || uri == Xmlns ||
        (prefix == "xml" ? uri != Xml : uri == Xml) || (prefix.Length != 0 && uri.Length == 0);

    public void Push(string elementName, IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        int elementColon = ValidateQName(elementName.AsSpan());
        ReadOnlySpan<char> prefix = elementColon < 0 ? ReadOnlySpan<char>.Empty : elementName.AsSpan(0, elementColon);
        if (prefix.SequenceEqual("xmlns")) throw new FormatException("Reserved element prefix.");
        if (attributes.Count == 0)
        {
            frames.Push(new Frame(null, Resolve(prefix).Uri));
            return;
        }
        List<Change>? undo = null;
        try
        {
            var lexical = attributes.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
            int prefixedAttributes = 0;
            for (int i = 0; i < attributes.Count; i++)
            {
                var attribute = attributes[i];
                int colon = ValidateQName(attribute.Key.AsSpan());
                if (lexical != null && !lexical.Add(attribute.Key)) throw new FormatException("Duplicate attribute.");
                if (!IsDeclaration(attribute.Key))
                {
                    if (colon >= 0) prefixedAttributes++;
                    continue;
                }
                string declared = colon < 0 ? "" : attribute.Key[(colon + 1)..];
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
            if (prefixedAttributes != 0)
            {
                var expanded = prefixedAttributes > 1 ? new HashSet<(Binding, string)>() : null;
                for (int i = 0; i < attributes.Count; i++)
                {
                    var attribute = attributes[i];
                    int colon = attribute.Key.IndexOf(':');
                    if (IsDeclaration(attribute.Key) || colon < 0) continue;
                    // Production callers own the staged lists; these same strings passed validation above.
                    Binding binding = Resolve(attribute.Key.AsSpan(0, colon));
                    // Unprefixed duplicates are lexical; ordinary prefixes cannot bind Empty.
                    if (expanded != null && !expanded.Add((binding, attribute.Key[(colon + 1)..])))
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
        int colon = ValidateQName(qname.AsSpan());
        if (IsDeclaration(qname)) return Xmlns;
        return colon < 0 ? "" : Resolve(qname.AsSpan(0, colon)).Uri;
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

    private Binding Resolve(ReadOnlySpan<char> prefix)
    {
        if (prefix.SequenceEqual("xml")) return XmlBinding;
        if (activePrefixes != null && activePrefixes.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(prefix, out Binding? value)) return value;
        if (prefix.Length == 0) return Empty;
        throw new FormatException("Unbound namespace prefix.");
    }

    private int ValidateQName(ReadOnlySpan<char> qname)
    {
        int colon = qname.IndexOf(':');
        if ((colon >= 0 && !XmlNameCharacters.IsNCName(qname[..colon], fourthEdition)) ||
            !XmlNameCharacters.IsNCName(colon < 0 ? qname : qname[(colon + 1)..], fourthEdition))
            throw new FormatException("Invalid QName.");
        return colon;
    }
}
