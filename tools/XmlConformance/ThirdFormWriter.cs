using System.Text;
using System.Xml;

namespace XmlConformance;

// Tool-only: caller authenticates the finite grammar and validates through EOF.
// Not a general DTD canonicalizer; declaration output has three finite profiles.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "In-memory MemoryStream holds no unmanaged resources and is finalized without native leaks.")]
internal sealed class ThirdFormWriter
{
    private const int Limit = 1024 * 1024;
    private readonly MemoryStream output = new();
    internal enum ContentModel { ElementOnly, Mixed, Any }
    private readonly IReadOnlyDictionary<string, ContentModel> mixed;
    private readonly Stack<string> elements = new();
    private bool root, complete, finished, failed;

    internal ThirdFormWriter(IReadOnlyDictionary<string, bool> mixed)
    {
        ArgumentNullException.ThrowIfNull(mixed);
        this.mixed = mixed.ToDictionary(p => p.Key, p => p.Value ? ContentModel.Mixed : ContentModel.ElementOnly, StringComparer.Ordinal);
    }

    internal ThirdFormWriter(IReadOnlyDictionary<string, ContentModel> model)
    {
        mixed = model ?? throw new ArgumentNullException(nameof(model));
    }

    // Caller admits only authenticated originals. Never copy InternalSubset.
    internal void ObserveDeclarations(byte[] bytes) => ObserveDeclarations(bytes, false);

    internal void ObserveDeclarations(byte[] bytes, bool multiple, bool publicOnly = false)
    {
        if (finished || failed || output.Length != 0 || root)
            throw new InvalidOperationException("Declaration metadata must precede events.");
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = new RejectAllResolver(),
                MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 4096
            };
            using var input = new MemoryStream(bytes, false);
            using var reader = XmlReader.Create(input, settings);
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            WriteDeclarations(document.DocumentType, multiple, publicOnly);
        }
        catch { failed = true; throw; }
    }

    private void WriteDeclarations(XmlDocumentType? dtd, bool multiple, bool publicOnly)
    {
        if (publicOnly && multiple) throw new NotSupportedException("Conflicting declaration profiles.");
        int count = multiple ? 2 : 1;
        if (dtd is null || !string.Equals(dtd.Name, multiple ? "root" : "doc", StringComparison.Ordinal) || !string.IsNullOrEmpty(dtd.PublicId)
            || !string.IsNullOrEmpty(dtd.SystemId) || dtd.Notations.Count != count || dtd.Entities.Count != (publicOnly ? 0 : count))
            throw new NotSupportedException("Declaration metadata outside finite profile.");
        var notations = dtd.Notations.Cast<XmlNotation>().ToList();
        var entities = dtd.Entities.Cast<XmlEntity>().ToList();
        // Exact finite allowlist. Relative identifiers are direct filenames, not resolution requests.
        foreach (var n in notations)
            if (publicOnly
                ? !string.Equals(n.Name, "n", StringComparison.Ordinal) || !string.Equals(n.PublicId, "whatever", StringComparison.Ordinal) || !string.IsNullOrEmpty(n.SystemId)
                : !string.IsNullOrEmpty(n.PublicId) || (multiple
                    ? (n.Name, n.SystemId) is not (("gif", "gif") or ("UTF-8", "UTF-8"))
                    : (n.Name, n.SystemId) != ("n", "http://www.w3.org/")))
                throw new NotSupportedException("Unsupported notation metadata.");
        foreach (var e in entities)
            if (!string.IsNullOrEmpty(e.PublicId) || (multiple
                ? (e.Name, e.SystemId, e.NotationName) is not (("xmltech", "xmltech.gif", "gif") or ("IBMlogo", "IBMlogo.gif", "gif"))
                : (e.Name, e.SystemId, e.NotationName) != ("e", "http://www.w3.org/", "n")))
                throw new NotSupportedException("Unsupported unparsed entity metadata.");
        notations.Sort((a, b) => CompareNames(a.Name, b.Name));
        entities.Sort((a, b) => CompareNames(a.Name, b.Name));
        Write("<!DOCTYPE " + dtd.Name + " [\n");
        // Original ZIP sun/cxml.html DTD2 (inherited by DTD3) permits PUBLIC without a SystemLiteral.
        // Reference SHA-256: a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc.
        foreach (var n in notations)
            Write("<!NOTATION " + n.Name + (publicOnly ? " PUBLIC '" + n.PublicId : " SYSTEM '" + n.SystemId) + "'>\n");
        foreach (var e in entities) Write("<!ENTITY " + e.Name + " SYSTEM '" + e.SystemId + "' NDATA " + e.NotationName + ">\n");
        Write("]>\n");
    }

    private sealed class RejectAllResolver : XmlResolver
    {
        public override System.Net.ICredentials? Credentials { set { } }
        public override Uri ResolveUri(Uri? baseUri, string? relativeUri) =>
            throw new NotSupportedException("Metadata external resolution forbidden.");
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
            throw new NotSupportedException("Metadata external retrieval forbidden.");
    }

    internal void Observe(XmlReader reader)
    {
        if (finished || failed) throw new InvalidOperationException("Third Form writer is closed.");
        try { ObserveCore(reader); }
        catch { failed = true; throw; }
    }

    private void ObserveCore(XmlReader reader)
    {
        switch (reader.NodeType)
        {
            case XmlNodeType.DocumentType:
                // The caller supplies the authenticated finite model, not DTD text.
                break;
            case XmlNodeType.Element:
                if (elements.Count >= 128 || !mixed.ContainsKey(reader.Name))
                    throw new NotSupportedException("Element outside finite declared profile.");
                root = true;
                string name = reader.Name;
                bool empty = reader.IsEmptyElement;
                Write("<" + name);
                var attributes = new List<(string Name, string Value)>();
                if (reader.AttributeCount > 128) throw new NotSupportedException("Attribute limit.");
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    attributes.Add((reader.Name, reader.Value));
                }
                reader.MoveToElement();
                attributes.Sort((a, b) => CompareNames(a.Name, b.Name));
                foreach (var a in attributes)
                {
                    Write(" " + a.Name + "=\""); Escape(a.Value); Write("\"");
                }
                Write(">");
                if (empty) { Write("</" + name + ">"); complete = elements.Count == 0; }
                else elements.Push(name);
                break;
            case XmlNodeType.EndElement:
                if (elements.Count == 0 || !string.Equals(elements.Pop(), reader.Name, StringComparison.Ordinal))
                    throw new NotSupportedException("Unbalanced events.");
                Write("</" + reader.Name + ">");
                complete = elements.Count == 0;
                break;
            case XmlNodeType.Whitespace:
            case XmlNodeType.SignificantWhitespace:
                if (elements.Count == 0) break;
                var content = mixed[elements.Peek()];
                bool isMixed = content != ContentModel.ElementOnly;
                // ANY whitespace is data even when System.Xml reports Whitespace.
                // System.Xml uses SignificantWhitespace for xml:space='preserve',
                // even in element-only content. The declared model still wins there.
                if (content == ContentModel.Mixed && reader.NodeType != XmlNodeType.SignificantWhitespace
                    || !isMixed && reader.NodeType == XmlNodeType.SignificantWhitespace && reader.XmlSpace != XmlSpace.Preserve)
                    throw new NotSupportedException("Inconsistent validating whitespace designation.");
                if (isMixed) Escape(reader.Value);
                break;
            case XmlNodeType.Text:
            case XmlNodeType.CDATA:
                if (elements.Count == 0 || mixed[elements.Peek()] == ContentModel.ElementOnly)
                    throw new NotSupportedException("Text outside mixed content; whitespace designation inconsistent.");
                Escape(reader.Value);
                break;
            case XmlNodeType.ProcessingInstruction:
                Write("<?" + reader.Name + " " + reader.Value + "?>");
                break;
            case XmlNodeType.Comment:
            case XmlNodeType.XmlDeclaration:
                break;
            default:
                throw new NotSupportedException("Unsupported Third Form event: " + reader.NodeType);
        }
    }

    internal byte[] Finish()
    {
        if (failed || finished || !root || !complete || elements.Count != 0)
            throw new InvalidOperationException("Incomplete Third Form events.");
        finished = true;
        return output.ToArray();
    }

    private void Write(string value)
    {
        int count = Encoding.UTF8.GetByteCount(value);
        if (count > Limit - output.Length) throw new NotSupportedException("Third Form output byte limit.");
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        output.Write(bytes);
    }

    private void Escape(string value)
    {
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            string? escaped = value[i] switch
            {
                '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;",
                '\t' => "&#9;", '\n' => "&#10;", '\r' => "&#13;", _ => null
            };
            if (escaped is null) continue;
            Write(value[start..i]); Write(escaped); start = i + 1;
        }
        Write(value[start..]);
    }

    private static int CompareNames(string left, string right)
    {
        var a = left.EnumerateRunes(); var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            int order = a.Current.Value.CompareTo(b.Current.Value);
            if (order != 0) return order;
        }
        return b.MoveNext() ? -1 : 0;
    }
}
