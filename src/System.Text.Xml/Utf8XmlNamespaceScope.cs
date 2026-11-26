using System;
using System.Collections.Generic;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

// Frames retain only local declarations, never copies of inherited bindings.
internal sealed class Utf8XmlNamespaceScope
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private sealed record Frame(Dictionary<string, string> Bindings, string ElementNamespace);
    private readonly Stack<Frame> frames = new();
    public string ElementNamespace => frames.Peek().ElementNamespace;
    public static bool IsDeclaration(string qname) => qname == "xmlns" || qname.StartsWith("xmlns:", StringComparison.Ordinal);

    internal static bool InvalidBinding(string prefix, string uri) => prefix == "xmlns" || uri == Xmlns ||
        (prefix == "xml" ? uri != Xml : uri == Xml) || (prefix.Length != 0 && uri.Length == 0);

    public void Push(string elementName, IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        Split(elementName, out string prefix, out _);
        if (prefix == "xmlns") throw new FormatException("Reserved element prefix.");
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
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
            local.Add(declared, uri);
        }
        string elementUri = Resolve(prefix, local);
        var expanded = new HashSet<(string, string)>();
        foreach (var attribute in attributes)
        {
            if (IsDeclaration(attribute.Key)) continue;
            Split(attribute.Key, out string p, out string name);
            string uri = p.Length == 0 ? "" : Resolve(p, local);
            if (!expanded.Add((uri, name))) throw new FormatException("Duplicate expanded attribute.");
        }
        frames.Push(new Frame(local, elementUri));
    }

    public string AttributeNamespace(string qname)
    {
        Split(qname, out string prefix, out _);
        if (IsDeclaration(qname)) return Xmlns;
        return prefix.Length == 0 ? "" : Resolve(prefix, null);
    }
    public void Pop() => frames.Pop();

    private string Resolve(string prefix, Dictionary<string, string>? local)
    {
        if (prefix == "xml") return Xml;
        if (local != null && local.TryGetValue(prefix, out string? value)) return value;
        foreach (Frame frame in frames)
            if (frame.Bindings.TryGetValue(prefix, out value)) return value;
        if (prefix.Length == 0) return "";
        throw new FormatException("Unbound namespace prefix.");
    }

    private static void Split(string qname, out string prefix, out string local)
    {
        int colon = qname.IndexOf(':');
        prefix = colon < 0 ? "" : qname.Substring(0, colon);
        local = colon < 0 ? qname : qname.Substring(colon + 1);
        if ((colon >= 0 && !NcName(prefix)) || !NcName(local))
            throw new FormatException("Invalid QName.");
    }
    private static bool NcName(string name)
    {
        if (name.Length == 0) return false;
        for (int i = 0; i < name.Length; i++)
        {
            int c = name[i];
            bool start = i == 0;
            if (char.IsHighSurrogate(name[i]))
            {
                if (i + 1 == name.Length || !char.IsLowSurrogate(name[i + 1])) return false;
                c = char.ConvertToUtf32(name[i], name[++i]);
            }
            else if (char.IsLowSurrogate(name[i])) return false;
            if (c == ':' || !(start ? XmlNameCharacters.IsStart(c) : XmlNameCharacters.IsCharacter(c))) return false;
        }
        return true;
    }
}
