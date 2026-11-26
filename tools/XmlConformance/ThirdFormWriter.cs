using System.Text;
using System.Xml;

namespace XmlConformance;

// Tool-only: caller authenticates the finite grammar and validates through EOF.
// Not a general DTD canonicalizer; declaration output is a finite singleton profile.
internal sealed class ThirdFormWriter
{
    private const int Limit = 1024 * 1024;
    private readonly MemoryStream output = new();
    private readonly IReadOnlyDictionary<string, bool> mixed;
    private readonly Stack<string> elements = new();
    private bool root, complete, finished, failed;

    internal ThirdFormWriter(IReadOnlyDictionary<string, bool> mixed)
    {
        this.mixed = mixed ?? throw new ArgumentNullException(nameof(mixed));
    }

    // Caller admits only authenticated valid-sa-091 bytes. Never copy InternalSubset.
    internal void ObserveDeclarations(byte[] bytes)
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
            var dtd = document.DocumentType;
            if (dtd is null || dtd.Name != "doc" || !string.IsNullOrEmpty(dtd.PublicId)
                || !string.IsNullOrEmpty(dtd.SystemId) || dtd.Notations.Count != 1 || dtd.Entities.Count != 1
                || dtd.Notations.Item(0) is not XmlNotation notation
                || dtd.Entities.Item(0) is not XmlEntity entity
                || notation.Name != "n" || entity.Name != "e" || entity.NotationName != notation.Name
                || !string.IsNullOrEmpty(notation.PublicId) || !string.IsNullOrEmpty(entity.PublicId)
                || notation.SystemId != "http://www.w3.org/" || entity.SystemId != notation.SystemId)
                throw new NotSupportedException("Declaration metadata outside finite profile.");
            // Each declaration class has one name, so ordinal name ordering is trivial.
            Write("<!DOCTYPE " + dtd.Name + " [\n");
            Write("<!NOTATION " + notation.Name + " SYSTEM '" + notation.SystemId + "'>\n");
            Write("<!ENTITY " + entity.Name + " SYSTEM '" + entity.SystemId + "' NDATA " + entity.NotationName + ">\n]>\n");
        }
        catch { failed = true; throw; }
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
                if (elements.Count == 0 || elements.Pop() != reader.Name)
                    throw new NotSupportedException("Unbalanced events.");
                Write("</" + reader.Name + ">");
                complete = elements.Count == 0;
                break;
            case XmlNodeType.Whitespace:
            case XmlNodeType.SignificantWhitespace:
                if (elements.Count == 0) break;
                bool isMixed = mixed[elements.Peek()];
                // System.Xml uses SignificantWhitespace for xml:space='preserve',
                // even in element-only content. The declared model still wins there.
                if (isMixed && reader.NodeType != XmlNodeType.SignificantWhitespace
                    || !isMixed && reader.NodeType == XmlNodeType.SignificantWhitespace && reader.XmlSpace != XmlSpace.Preserve)
                    throw new NotSupportedException("Inconsistent validating whitespace designation.");
                if (isMixed) Escape(reader.Value);
                break;
            case XmlNodeType.Text:
            case XmlNodeType.CDATA:
                if (elements.Count == 0 || !mixed[elements.Peek()])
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
