using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

// Frames retain only local declarations, never copies of inherited bindings.
internal sealed class Utf8XmlNamespaceScope
{
    private readonly bool fourthEdition;
    private readonly bool xml11;
    internal Utf8XmlNamespaceScope(bool fourthEdition = false, bool xml11 = false)
    {
        this.fourthEdition = fourthEdition;
        this.xml11 = xml11;
    }
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    // A plain class deliberately retains reference equality/hash identity.
    private sealed class Binding(string uri)
    {
        public string Uri { get; } = uri;
        public int References;
    }
    private readonly record struct Change(string Prefix, Binding Binding, Binding? Previous);
    private readonly record struct Frame(int UndoStart, int UndoCount, string ElementNamespace);
    private static readonly Binding Empty = new("");
    private static readonly Binding XmlBinding = new(Xml);
    private Dictionary<string, Binding>? activeUris;
    private Dictionary<string, Binding>? activePrefixes;
    private string? cachedPrefix;
    private Binding? cachedBinding;
    private HashSet<string>? lexicalScratch;
    private List<(Binding Binding, string Key, int Colon)>? prefixedScratch;
    private HashSet<(Binding, string)>? expandedScratch;
    private List<Change>? undoStack;
    private Stack<Frame>? frames;
    private int emptyDepth;
    public string ElementNamespace => frames is { Count: > 0 } ? frames.Peek().ElementNamespace : emptyDepth > 0 ? "" : (frames ??= new Stack<Frame>()).Peek().ElementNamespace;

    internal bool FourthEdition => fourthEdition;
    internal bool Xml11 => xml11;

    internal bool HasDefaultNamespace => activePrefixes is not null &&
        activePrefixes.TryGetValue("", out Binding? binding) && binding.Uri.Length != 0;

    internal bool TryLookupActiveNamespace(string prefix, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? uri)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            uri = Xml;
            return true;
        }
        if (activePrefixes is not null && activePrefixes.TryGetValue(prefix, out Binding? binding))
        {
            if (xml11 && prefix.Length != 0 && binding.Uri.Length == 0)
            {
                uri = null;
                return false;
            }
            uri = binding.Uri;
            return true;
        }
        if (prefix.Length == 0)
        {
            uri = string.Empty;
            return true;
        }
        uri = null;
        return false;
    }

    internal void Reset()
    {
        activeUris?.Clear();
        activePrefixes?.Clear();
        cachedPrefix = null;
        cachedBinding = null;
        lexicalScratch?.Clear();
        prefixedScratch?.Clear();
        expandedScratch?.Clear();
        undoStack?.Clear();
        frames?.Clear();
        emptyDepth = 0;
    }

    internal void AddInheritedBinding(string prefix, string uri)
    {
        if (prefix.Length != 0 && !XmlNameCharacters.IsNCName(prefix.AsSpan(), fourthEdition))
            ThrowHelper.ThrowArgumentException("Invalid namespace prefix.", nameof(prefix));
        if (InvalidBinding(prefix, uri, xml11))
            ThrowHelper.ThrowFormatException("Invalid namespace declaration.");

        activePrefixes ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
        if (activePrefixes.TryGetValue(prefix, out Binding? previous))
            Release(previous);
        Binding binding = Acquire(uri);
        activePrefixes[prefix] = binding;
        cachedPrefix = prefix;
        cachedBinding = binding;
    }

    // Raw admission observes the actual effective scope, not the adapter's binding history.
    internal int RawBindingCount
    {
        get
        {
            int count = 0;
            if (activePrefixes is not null)
            {
                foreach (var binding in activePrefixes)
                    if (!xml11 || binding.Key.Length == 0 || binding.Value.Uri.Length != 0)
                        count++;
            }
            if (activePrefixes?.ContainsKey("") != true) count++;
            if (activePrefixes?.ContainsKey("xml") != true) count++;
            return count;
        }
    }

    internal IEnumerable<KeyValuePair<string, string>> RawBindings()
    {
        if (activePrefixes is not null)
            foreach (var binding in activePrefixes)
                if (!xml11 || binding.Key.Length == 0 || binding.Value.Uri.Length != 0)
                    yield return new(binding.Key, binding.Value.Uri);
        if (activePrefixes?.ContainsKey("") != true) yield return new("", "");
        if (activePrefixes?.ContainsKey("xml") != true) yield return new("xml", Xml);
    }
    public static bool IsDeclaration(string qname) => string.Equals(qname, "xmlns", StringComparison.Ordinal) || qname.StartsWith("xmlns:", StringComparison.Ordinal);

    internal static bool InvalidBinding(string prefix, string uri, bool xml11 = false) => string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal) ||
        (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, Xml, StringComparison.Ordinal) : string.Equals(uri, Xml, StringComparison.Ordinal)) || (!xml11 && prefix.Length != 0 && uri.Length == 0);

    private void EnsureFrames()
    {
        frames ??= new Stack<Frame>();
        while (emptyDepth > 0)
        {
            frames.Push(new Frame(0, 0, ""));
            emptyDepth--;
        }
    }

    internal void PushValidated(string elementName, IReadOnlyList<KeyValuePair<string, string>>? attributes)
    {
        if (attributes is null || attributes.Count == 0)
        {
            if (activePrefixes is null && (frames is null || frames.Count == 0))
            {
                emptyDepth++;
                return;
            }
            EnsureFrames();
            frames!.Push(new Frame(undoStack?.Count ?? 0, 0, Resolve(ReadOnlySpan<char>.Empty).Uri));
            return;
        }
        Push(elementName, attributes);
    }

    internal void PushPrevalidated(string elementName, int elementColon, bool elementValidQName,
        ReadOnlySpan<Utf8XmlWriter.PendingAttribute> attributes)
    {
        if (!elementValidQName) elementColon = ValidateQName(elementName.AsSpan());
        ReadOnlySpan<char> prefix = elementColon < 0 ? ReadOnlySpan<char>.Empty : elementName.AsSpan(0, elementColon);
        if (prefix is "xmlns") ThrowHelper.ThrowFormatException("Reserved element prefix.");
        if (attributes.IsEmpty)
        {
            if (elementColon < 0 && activePrefixes is null && (frames is null || frames.Count == 0))
            {
                emptyDepth++;
                return;
            }
            if (emptyDepth != 0) EnsureFrames(); else frames ??= new Stack<Frame>();
            frames!.Push(new Frame(undoStack?.Count ?? 0, 0, Resolve(prefix).Uri));
            return;
        }
        if (attributes.Length == 1)
        {
            ref readonly var single = ref attributes[0];
            if (single.IsValidQName && !single.IsDeclaration)
            {
                string singleElementUri = Resolve(prefix).Uri;
                if (single.ColonIndex >= 0) Resolve(single.Name.AsSpan(0, single.ColonIndex));
                if (emptyDepth != 0) EnsureFrames(); else frames ??= new Stack<Frame>();
                frames!.Push(new Frame(undoStack?.Count ?? 0, 0, singleElementUri));
                return;
            }
        }
        int undoStart = undoStack?.Count ?? 0;
        int undoCount = 0;
        List<(Binding Binding, string Key, int Colon)>? prefixed = null;
        HashSet<(Binding, string)>? expanded = null;
        try
        {
            int prefixedAttributes = 0;
            for (int i = 0; i < attributes.Length; i++)
            {
                ref readonly var attribute = ref attributes[i];
                int colon = attribute.IsValidQName ? attribute.ColonIndex : ValidateQName(attribute.Name.AsSpan());
                if (!attribute.IsDeclaration)
                {
                    if (colon >= 0) prefixedAttributes++;
                    continue;
                }
                string declared = colon < 0 ? "" : attribute.Name[(colon + 1)..];
                string uri = attribute.Value;
                if (InvalidBinding(declared, uri, xml11))
                    ThrowHelper.ThrowFormatException("Invalid namespace declaration.");
                activePrefixes ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
                activePrefixes.TryGetValue(declared, out Binding? previous);
                Binding binding = Acquire(uri);
                try
                {
                    (undoStack ??= new List<Change>()).Add(new Change(declared, binding, previous));
                    undoCount++;
                }
                catch { Release(binding); throw; }
                activePrefixes[declared] = binding;
                cachedPrefix = declared;
                cachedBinding = binding;
            }
            string elementUri = Resolve(prefix).Uri;
            if (prefixedAttributes == 1)
            {
                for (int i = 0; i < attributes.Length; i++)
                {
                    ref readonly var attribute = ref attributes[i];
                    if (attribute.ColonIndex >= 0 && !attribute.IsDeclaration)
                    {
                        Resolve(attribute.Name.AsSpan(0, attribute.ColonIndex));
                        break;
                    }
                }
            }
            else if (prefixedAttributes > 1)
            {
                if (prefixedAttributes <= 8)
                {
                    prefixed = prefixedScratch ??= new List<(Binding, string, int)>(8);
                    prefixed.Clear();
                }
                else
                {
                    expanded = expandedScratch ??= new HashSet<(Binding, string)>();
                    expanded.Clear();
                }
                for (int i = 0; i < attributes.Length; i++)
                {
                    ref readonly var attribute = ref attributes[i];
                    int colon = attribute.ColonIndex;
                    if (colon < 0 || attribute.IsDeclaration) continue;
                    Binding binding = Resolve(attribute.Name.AsSpan(0, colon));
                    if (prefixed is not null)
                    {
                        ReadOnlySpan<char> local = attribute.Name.AsSpan(colon + 1);
                        for (int j = 0; j < prefixed.Count; j++)
                        {
                            var prior = prefixed[j];
                            if (ReferenceEquals(prior.Binding, binding) &&
                                prior.Key.AsSpan(prior.Colon + 1).SequenceEqual(local))
                                ThrowHelper.ThrowFormatException("Duplicate expanded attribute.");
                        }
                        prefixed.Add((binding, attribute.Name, colon));
                    }
                    else if (!expanded!.Add((binding, attribute.Name[(colon + 1)..])))
                    {
                        ThrowHelper.ThrowFormatException("Duplicate expanded attribute.");
                    }
                }
            }
            EnsureFrames();
            frames!.Push(new Frame(undoStart, undoCount, elementUri));
        }
        catch
        {
            Restore(undoStart, undoCount);
            throw;
        }
        finally
        {
            prefixed?.Clear();
            if (expanded is not null)
            {
                if (expanded.Count > 64) expandedScratch = null;
                expanded.Clear();
            }
        }
    }

    public void Push(string elementName, IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        int elementColon = ValidateQName(elementName.AsSpan());
        ReadOnlySpan<char> prefix = elementColon < 0 ? ReadOnlySpan<char>.Empty : elementName.AsSpan(0, elementColon);
        if (prefix is "xmlns") ThrowHelper.ThrowFormatException("Reserved element prefix.");
        if (attributes.Count == 0)
        {
            if (elementColon < 0 && activePrefixes is null && (frames is null || frames.Count == 0))
            {
                emptyDepth++;
                return;
            }
            EnsureFrames();
            frames!.Push(new Frame(undoStack?.Count ?? 0, 0, Resolve(prefix).Uri));
            return;
        }
        int undoStart = undoStack?.Count ?? 0;
        int undoCount = 0;
        HashSet<string>? lexical = null;
        List<(Binding Binding, string Key, int Colon)>? prefixed = null;
        HashSet<(Binding, string)>? expanded = null;
        try
        {
            if (attributes.Count > 8)
            {
                lexical = lexicalScratch ??= new HashSet<string>(StringComparer.Ordinal);
                lexical.Clear();
            }
            int prefixedAttributes = 0;
            for (int i = 0; i < attributes.Count; i++)
            {
                var attribute = attributes[i];
                int colon = ValidateQName(attribute.Key.AsSpan());
                if (lexical is not null)
                {
                    if (!lexical.Add(attribute.Key)) ThrowHelper.ThrowFormatException("Duplicate attribute.");
                }
                else
                {
                    for (int j = 0; j < i; j++)
                        if (string.Equals(attributes[j].Key, attribute.Key, StringComparison.Ordinal))
                            ThrowHelper.ThrowFormatException("Duplicate attribute.");
                }
                if (!IsDeclaration(attribute.Key))
                {
                    if (colon >= 0) prefixedAttributes++;
                    continue;
                }
                string declared = colon < 0 ? "" : attribute.Key[(colon + 1)..];
                string uri = attribute.Value;
                if (InvalidBinding(declared, uri, xml11))
                    ThrowHelper.ThrowFormatException("Invalid namespace declaration.");
                activePrefixes ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
                activePrefixes.TryGetValue(declared, out Binding? previous);
                Binding binding = Acquire(uri);
                try
                {
                    (undoStack ??= new List<Change>()).Add(new Change(declared, binding, previous));
                    undoCount++;
                }
                catch { Release(binding); throw; }
                activePrefixes[declared] = binding;
                cachedPrefix = declared;
                cachedBinding = binding;
            }
            string elementUri = Resolve(prefix).Uri;
            if (prefixedAttributes == 1)
            {
                for (int i = 0; i < attributes.Count; i++)
                {
                    var attribute = attributes[i];
                    int colon = attribute.Key.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0 && !IsDeclaration(attribute.Key))
                    {
                        Resolve(attribute.Key.AsSpan(0, colon));
                        break;
                    }
                }
            }
            else if (prefixedAttributes > 1)
            {
                if (prefixedAttributes <= 8)
                {
                    prefixed = prefixedScratch ??= new List<(Binding, string, int)>(8);
                    prefixed.Clear();
                }
                else
                {
                    expanded = expandedScratch ??= new HashSet<(Binding, string)>();
                    expanded.Clear();
                }
                for (int i = 0; i < attributes.Count; i++)
                {
                    var attribute = attributes[i];
                    int colon = attribute.Key.IndexOf(':', StringComparison.Ordinal);
                    if (colon < 0 || IsDeclaration(attribute.Key)) continue;
                    // Production callers own the staged lists; these same strings passed validation above.
                    Binding binding = Resolve(attribute.Key.AsSpan(0, colon));
                    if (prefixed is not null)
                    {
                        ReadOnlySpan<char> local = attribute.Key.AsSpan(colon + 1);
                        for (int j = 0; j < prefixed.Count; j++)
                        {
                            var prior = prefixed[j];
                            if (ReferenceEquals(prior.Binding, binding) &&
                                prior.Key.AsSpan(prior.Colon + 1).SequenceEqual(local))
                                ThrowHelper.ThrowFormatException("Duplicate expanded attribute.");
                        }
                        prefixed.Add((binding, attribute.Key, colon));
                    }
                    else if (!expanded!.Add((binding, attribute.Key[(colon + 1)..])))
                    {
                        // Unprefixed duplicates are lexical; ordinary prefixes cannot bind Empty.
                        ThrowHelper.ThrowFormatException("Duplicate expanded attribute.");
                    }
                }
            }
            // Publish only after validation; any earlier failure releases every acquisition.
            EnsureFrames();
            frames!.Push(new Frame(undoStart, undoCount, elementUri));
        }
        catch
        {
            Restore(undoStart, undoCount);
            throw;
        }
        finally
        {
            if (lexical is not null)
            {
                if (lexical.Count > 64) lexicalScratch = null;
                lexical.Clear();
            }
            prefixed?.Clear();
            if (expanded is not null)
            {
                if (expanded.Count > 64) expandedScratch = null;
                expanded.Clear();
            }
        }
    }

    public string AttributeNamespace(string qname)
    {
        int colon = ValidateQName(qname.AsSpan());
        if (IsDeclaration(qname)) return XmlnsNamespace;
        return colon < 0 ? "" : Resolve(qname.AsSpan(0, colon)).Uri;
    }

    internal string AttributeNamespaceValidated(string qname)
    {
        if (IsDeclaration(qname)) return XmlnsNamespace;
        int colon = qname.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? "" : Resolve(qname.AsSpan(0, colon)).Uri;
    }

    public void Pop()
    {
        if (frames is null || frames.Count == 0)
        {
            if (emptyDepth > 0) { emptyDepth--; return; }
            (frames ??= new Stack<Frame>()).Pop();
            return;
        }
        Frame frame = frames.Pop();
        if (frame.UndoCount != 0) Restore(frame.UndoStart, frame.UndoCount);
    }

    private void Restore(int undoStart, int undoCount)
    {
        if (undoCount == 0) return;
        for (int i = undoStart + undoCount - 1; i >= undoStart; i--)
        {
            Change change = undoStack![i];
            if (change.Previous == null) activePrefixes!.Remove(change.Prefix);
            else activePrefixes![change.Prefix] = change.Previous;
            Release(change.Binding);
        }
        undoStack!.RemoveRange(undoStart, undoCount);
        cachedPrefix = null;
        cachedBinding = null;
    }

    private Binding Acquire(string uri)
    {
        if (uri.Length == 0) return Empty;
        if (string.Equals(uri, Xml, StringComparison.Ordinal)) return XmlBinding;
        activeUris ??= new Dictionary<string, Binding>(StringComparer.Ordinal);
        ref Binding? binding = ref CollectionsMarshal.GetValueRefOrAddDefault(activeUris, uri, out bool exists);
        if (!exists)
            binding = new Binding(uri);
        binding!.References++;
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
        if (cachedBinding is not null && prefix.SequenceEqual(cachedPrefix))
        {
            if (xml11 && prefix.Length != 0 && cachedBinding.Uri.Length == 0)
                ThrowHelper.ThrowFormatException("Unbound namespace prefix.");
            return cachedBinding;
        }
        if (prefix is "xml") return XmlBinding;
        if (activePrefixes != null && activePrefixes.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(prefix, out Binding? value))
        {
            if (xml11 && prefix.Length != 0 && value.Uri.Length == 0)
                ThrowHelper.ThrowFormatException("Unbound namespace prefix.");
            return value;
        }
        if (prefix.Length == 0) return Empty;
        ThrowHelper.ThrowFormatException("Unbound namespace prefix.");
        return Empty;
    }

    private int ValidateQName(ReadOnlySpan<char> qname)
    {
        int colon = qname.IndexOf(':');
        if ((colon >= 0 && !XmlNameCharacters.IsNCName(qname[..colon], fourthEdition)) ||
            !XmlNameCharacters.IsNCName(colon < 0 ? qname : qname[(colon + 1)..], fourthEdition))
            ThrowHelper.ThrowFormatException("Invalid QName.");
        return colon;
    }
}
