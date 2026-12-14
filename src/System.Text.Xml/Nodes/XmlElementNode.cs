using System.Text.Xml.Serialization;

namespace System.Text.Xml.Nodes;

/// <summary>An owned XML element with editable attributes and ordered mixed content.</summary>
/// <remarks>
/// Declare a property of this type with the element's mapped name and namespace.
/// The snapshot retains strings independently of the reader. Text and CDATA share
/// the same representation. Comments and processing instructions are omitted.
/// </remarks>
[XmlConverter(typeof(XmlElementNodeConverter))]
public sealed partial class XmlElementNode : XmlNode
{
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private enum Kind : byte { Start, Attribute, Text, End }
    private readonly record struct Part(Kind Kind, string Prefix, string Name, string Namespace, string Value);

    // Grow without copying earlier events or creating a document-sized array.
    // Keep small snapshots small. The largest event block is about 5 KiB on x64.
    private class Block(int capacity)
    {
        internal readonly Part[] Parts = new Part[capacity];
        internal int Count;
        internal Block? Next;
    }

    private Block _first;
    private int _depth;

    private XmlElementNode() => _first = new Block(4);

    /// <summary>The local name of the captured element.</summary>
    public string LocalName => _first.Parts[0].Name;

    /// <summary>The namespace URI of the captured element.</summary>
    public string NamespaceUri => _first.Parts[0].Namespace;

    /// <summary>The original prefix, or the empty string for an unprefixed name.</summary>
    public string Prefix => _first.Parts[0].Prefix;

    /// <summary>Writes the entire subtree through normal escaped XML writer operations.</summary>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartElement(Prefix, LocalName, NamespaceUri);
        WriteContent(writer);
        writer.WriteEndElement();
    }

    internal XmlElementNode WriteStart(CoreXmlWriter writer, string name, string ns, int depth, XmlSerializerOptions options)
    {
        if (!string.Equals(LocalName, name, options.PropertyNameCaseInsensitive
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !string.Equals(NamespaceUri, ns, StringComparison.Ordinal))
            ThrowHelper.ThrowXmlProcessingException("The captured element does not match the mapped XML member.");
        // Pass this exact checked snapshot on to the converter/chunker. An
        // attached subtree may inherit new declarations on the next write.
        XmlElementNode snapshot = Snapshot(options.MaxDepth - depth);
        if (snapshot._depth > options.MaxDepth - depth)
            ThrowHelper.ThrowXmlProcessingException("The captured element exceeds the XML depth limit.");
        writer.WriteStartElement(Prefix, LocalName, NamespaceUri);
        return snapshot;
    }

    internal void WriteContent(CoreXmlWriter writer)
    {
        var cursor = new ContentCursor(this);
        while (cursor.WriteNext(writer, out string? text))
            if (text is not null) writer.WriteString(text);
    }

    // The surrounding serializer owns the root start and end. Give streaming
    // writers the text separately so large values can use the normal chunker.
    internal struct ContentCursor(XmlElementNode element)
    {
        private Block _block = element.Snapshot(int.MaxValue)._first;
        private int _index = 1;

        internal bool WriteNext(CoreXmlWriter writer, out string? text)
        {
            text = null;
            if (_index == _block.Count)
            {
                if (_block.Next is null) return false;
                _block = _block.Next;
                _index = 0;
            }
            ref readonly Part part = ref _block.Parts[_index++];
            switch (part.Kind)
            {
                case Kind.Start:
                    writer.WriteStartElement(part.Prefix, part.Name, part.Namespace);
                    break;
                case Kind.Attribute:
                    writer.WriteAttributeString(part.Prefix, part.Name, part.Namespace, part.Value);
                    break;
                case Kind.Text:
                    text = part.Value;
                    break;
                case Kind.End:
                    writer.WriteEndElement();
                    break;
            }
            return true;
        }
    }

    // Store events in one owned sequence. No node holds a reference to a
    // reader, transport, namespace stack or pooled buffer.
    internal sealed class Builder(int maxDepth, long characterLimit)
    {
        private readonly XmlElementNode _element = new();
        private Block? _last;
        // In a streaming read each active namespace binding owns one UTF-8 array.
        // Decode it once, even if many descendant names reuse a long URI.
        private Dictionary<byte[], string>? _uris;
        private long _remaining = characterLimit;
        private int _depth;

        private void Add(Part part)
        {
            _remaining -= (long)part.Prefix.Length + part.Name.Length + part.Value.Length;
            if (_remaining < 0) ThrowHelper.ThrowXmlProcessingException("Captured XML exceeds the character limit.");
            Block block = _last ??= _element._first;
            if (block.Count == block.Parts.Length)
            {
                block.Next = new Block(Math.Min(128, block.Count * 2));
                block = block.Next;
                _last = block;
            }
            block.Parts[block.Count++] = part;
        }

        internal string DecodeUri(byte[] utf8)
        {
            if (utf8.Length == 0) return string.Empty;
            _uris ??= [];
            if (!_uris.TryGetValue(utf8, out string? uri))
                _uris.Add(utf8, uri = Encoding.UTF8.GetString(utf8));
            return uri;
        }

        internal void Start(string prefix, string local, string ns)
        {
            if (++_depth > maxDepth) ThrowHelper.ThrowXmlProcessingException("Captured XML exceeds the depth limit.");
            _element._depth = Math.Max(_depth, _element._depth);
            Add(new Part(Kind.Start, prefix, local, ns, ""));
        }

        internal static void ChargeBinding(ref long remaining, int prefixLength, int uriLength)
        {
            remaining -= 1L + prefixLength + uriLength;
            if (remaining < 0)
                ThrowHelper.ThrowXmlProcessingException("Captured namespace bindings exceed the document character limit.");
        }

        internal void RootBindings(IDictionary<string, string> scope)
        {
            // QName values are opaque. Even a prefix unused by any name in
            // this subtree can be needed to interpret application data.
            foreach ((string prefix, string uri) in scope)
            {
                if (prefix is "xml" or "xmlns") continue;
                Declaration(prefix, uri);
            }
            if (!scope.ContainsKey(string.Empty)) Declaration("", "");
        }

        internal void Declaration(string prefix, string uri)
        {
            if (prefix.Length == 0) Attribute("", "xmlns", Xmlns, uri);
            else Attribute("xmlns", prefix, Xmlns, uri);
        }

        internal void Attribute(string prefix, string local, string ns, string value) =>
            Add(new Part(Kind.Attribute, prefix, local, ns, value));

        internal void Text(string value)
        {
            if (value.Length != 0) Add(new Part(Kind.Text, "", "", "", value));
        }

        internal bool End()
        {
            if (--_depth == 0) return true;
            Add(new Part(Kind.End, "", "", "", ""));
            return false;
        }

        internal XmlElementNode Finish() => _element;
    }
}

/// <summary>Reads and writes the ordered contents of an owned <see cref="XmlElementNode"/> member.</summary>
public sealed class XmlElementNodeConverter : XmlConverter<XmlElementNode>
{
    /// <summary>Reads exactly one element at the current position, advancing past its end.</summary>
    public override XmlElementNode Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        long? namespaceBudget = options.MaxCharactersInDocument;
        return ReadSnapshot(reader, options, ref namespaceBudget);
    }

    internal static XmlElementNode ReadSnapshot(CoreXmlReader reader, XmlSerializerOptions options, ref long? namespaceBudget)
    {
        long remaining = namespaceBudget ?? throw new NotSupportedException(
            "An ordered subtree cannot be captured during structural union classifier replay.");
        if (reader.NodeType != CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException("Expected an XML element.");
        var builder = new XmlElementNode.Builder(options.MaxDepth - reader.Depth, options.MaxCharactersInDocument);
        bool root = true;
        while (true)
        {
            bool complete = false;
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    builder.Start(reader.Prefix, reader.LocalName, reader.NamespaceURI);
                    if (root)
                    {
                        var scope = reader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml);
                        foreach ((string prefix, string uri) in scope)
                            if (prefix is not ("xml" or "xmlns") && uri.Length != 0)
                                XmlElementNode.Builder.ChargeBinding(ref remaining, prefix.Length, uri.Length);
                        namespaceBudget = remaining;
                        builder.RootBindings(scope);
                    }
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            if (root && string.Equals(reader.NamespaceURI, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
                                continue;
                            builder.Attribute(reader.Prefix, reader.LocalName, reader.NamespaceURI, reader.Value);
                        }
                        while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    if (reader.IsEmptyElement) complete = builder.End();
                    root = false;
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    builder.Text(reader.Value);
                    break;
                case CoreXmlNodeType.EndElement:
                    complete = builder.End();
                    break;
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    break;
                default:
                    ThrowHelper.ThrowXmlProcessingException("Unsupported node in captured XML.");
                    break;
            }
            bool next = reader.Read();
            XmlSerializer.ThrowIfReaderFailed(reader);
            if (complete) return builder.Finish();
            if (!next) ThrowHelper.ThrowXmlProcessingException("Unexpected end of captured XML.");
        }
    }

    /// <summary>Writes attributes and children into the already started mapped element.</summary>
    public override void Write(CoreXmlWriter writer, XmlElementNode value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        value.WriteContent(writer);
    }
}
