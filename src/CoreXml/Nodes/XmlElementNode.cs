using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using System.Text;

namespace CoreXml.Nodes;

/// <summary>An owned XML element with editable attributes and ordered mixed content.</summary>
/// <remarks>
/// Declare a property of this type with the element's mapped name and namespace, or parse
/// standalone XML with <see cref="Parse(ReadOnlySpan{byte}, XmlSerializerOptions?)"/>.
/// The subtree owns its strings independently of the reader and preserves elements, attributes,
/// text, CDATA sections, comments, processing instructions, and effective namespace bindings.
/// </remarks>
[XmlConverter(typeof(XmlElementNodeConverter))]
public sealed partial class XmlElementNode : XmlNode
{
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    private readonly string _localName;
    private readonly string _namespaceUri;
    private readonly string _prefix;
    private XmlElementNode? _parent;
    internal XmlDocumentNode? _document;
    // Inline single-item optimization: null (0), XmlNode / XmlAttributeNode (1), or List<T> (2+).
    private object? _children;
    private object? _attributes;
    private List<KeyValuePair<string, string>>? _declarations;
    private ChildNodeList? _childView;
    private AttributeNodeList? _attributeView;
    // Cached subtree height (>= 1), or 0 when invalidated by a child mutation.
    private int _maxRelativeDepth;

    private XmlElementNode(string localName, string namespaceUri, string prefix, XmlElementNode? parent)
    {
        _localName = localName;
        _namespaceUri = namespaceUri;
        _prefix = prefix;
        _parent = parent;
        _maxRelativeDepth = 1;
    }

    /// <summary>The local name of the element.</summary>
    public string LocalName => _localName;

    /// <summary>The namespace URI of the element, or the empty string.</summary>
    public string NamespaceUri => _namespaceUri;

    /// <summary>The namespace prefix, or the empty string for an unprefixed name.</summary>
    public string Prefix => _prefix;

    /// <summary>The containing parent element, or <see langword="null"/> if this element is a standalone root.</summary>
    public XmlElementNode? Parent => _parent;

    /// <summary>Indicates whether this element has any ordinary (non-declaration) attributes.</summary>
    public bool HasAttributes => _attributes is not null;

    internal bool HasChildren => _children is not null;

    /// <summary>Parses a standalone UTF-8 XML document into an owned <see cref="XmlElementNode"/>.</summary>
    public static XmlElementNode Parse(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions? options = null)
    {
        options = XmlSerializer.PrepareOptions(options);
        if (XmlElementNodeConverter.TryParseFastUtf8Document(utf8Xml, options, out XmlElementNode? fastRoot))
            return fastRoot!;
        if (XmlSerializer.IsByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ParseFromReader(byteReader, options);
            }
            finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
        }
        byte[] fallbackRented = System.Buffers.ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        try
        {
            utf8Xml.CopyTo(fallbackRented);
            using var stream = new MemoryStream(fallbackRented, 0, utf8Xml.Length, writable: false);
            return ParseFromStream(stream, options);
        }
        finally { CoreXml.Internal.ZeroingArrayPool.Return(fallbackRented); }
    }

    /// <summary>Parses a standalone XML string into an owned <see cref="XmlElementNode"/>.</summary>
    public static XmlElementNode Parse(string xml, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        options = XmlSerializer.PrepareOptions(options);
        using var text = new StringReader(xml);
        using CoreXmlReader reader = options.CreateReader(text);
        return ParseFromReader(reader, options);
    }

    /// <summary>Parses a standalone UTF-8/UTF-16 XML stream into an owned <see cref="XmlElementNode"/>; leaves the stream open.</summary>
    public static XmlElementNode Parse(Stream utf8Xml, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = XmlSerializer.PrepareOptions(options);
        return ParseFromStream(utf8Xml, options);
    }

    private static XmlElementNode ParseFromStream(Stream stream, XmlSerializerOptions options)
    {
        if (Internal.Platform.StreamCompat.IsDirectMemoryReadStream(stream) && !options.AllowDtd)
        {
            long startPos = stream.Position;
            long remaining = stream.Length - startPos;
            if (remaining > 0 && remaining <= 16 * 1024 * 1024)
            {
                int expected = (int)remaining;
                byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(expected);
                try
                {
                    int total = stream.ReadAtLeast(rented.AsSpan(0, expected), expected, throwOnEndOfStream: false);
                    if (XmlElementNodeConverter.TryParseFastUtf8Document(rented.AsSpan(0, total), options, out XmlElementNode? fastRoot))
                        return fastRoot!;
                    if (XmlSerializer.IsByteReaderEligible(rented.AsSpan(0, total), options))
                    {
                        using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, total, options, normalizeParserFailures: true, validatedUtf8: true);
                        return ParseFromReader(byteReader, options);
                    }
                    stream.Position = startPos;
                }
                finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
            }
        }
        using CoreXmlReader reader = options.CreateReader(stream);
        return ParseFromReader(reader, options);
    }

    private static XmlElementNode ParseFromReader(CoreXmlReader reader, XmlSerializerOptions options)
    {
        while (reader.Read())
        {
            XmlSerializer.ThrowIfReaderFailed(reader);
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.XmlDeclaration:
                case CoreXmlNodeType.DocumentType:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    continue;
                case CoreXmlNodeType.Element:
                {
                    long? budget = options.MaxCharactersInDocument;
                    XmlElementNode root = XmlElementNodeConverter.ReadSnapshot(reader, options, ref budget);
                    // ReadSnapshot already advanced one node past the matching EndElement.
                    while (!reader.EOF)
                    {
                        XmlSerializer.ThrowIfReaderFailed(reader);
                        switch (reader.NodeType)
                        {
                            case CoreXmlNodeType.None:
                            case CoreXmlNodeType.Whitespace:
                            case CoreXmlNodeType.Comment:
                            case CoreXmlNodeType.ProcessingInstruction:
                                break;
                            default:
                                ThrowHelper.ThrowXmlProcessingException("Unexpected content after the root element.");
                                break;
                        }
                        if (!reader.Read()) break;
                    }
                    XmlSerializer.ThrowIfReaderFailed(reader);
                    return root;
                }
                default:
                    ThrowHelper.ThrowXmlProcessingException("Expected an XML root element.");
                    break;
            }
        }
        XmlSerializer.ThrowIfReaderFailed(reader);
        ThrowHelper.ThrowXmlProcessingException("Expected an XML root element.");
        return null;
    }

    /// <summary>Serializes this element subtree to an XML string using the specified options.</summary>
    public string ToXmlString(XmlSerializerOptions? options = null)
    {
        options = XmlSerializer.PrepareOptions(options);
        int limit = options.MaxDepth;
        if (GetSubtreeDepth(limit) > limit)
            ThrowHelper.ThrowXmlProcessingException("The element subtree exceeds the XML depth limit.");
        var sb = new StringBuilder();
        using var text = new StringWriter(sb, CultureInfo.InvariantCulture);
        using (CoreXmlWriter writer = options.CreateCandidateWriter(text))
        {
            WriteTo(writer);
            writer.Flush();
        }
        return sb.ToString();
    }

    /// <summary>Writes the entire subtree through normal escaped XML writer operations.</summary>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartElement(_prefix, _localName, _namespaceUri);
        WriteContent(writer);
        writer.WriteEndElement();
    }

    /// <summary>
    /// Writes the entire subtree to a <see cref="Utf8XmlWriter"/>.
    /// Enable namespace and lexical modes on the writer as required by the subtree content.
    /// </summary>
    public override void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string rootDefaultNs = ResolveEffectiveDefaultNamespace();
        writer.StartElement(FormatQName(_prefix, _localName));
        // Read InheritsDefaultNamespace after StartElement so any pending xmlns on an open enclosing start tag is committed.
        bool outerHasDefaultNs = writer.InheritsDefaultNamespace;
        WriteUtf8RootDeclarations(writer, rootDefaultNs, outerHasDefaultNs);
        WriteUtf8Attributes(writer, this);
        if (_children is null)
        {
            writer.EndElement();
            return;
        }

        var stack = new InlineStack<Utf8WriteFrame>();
        stack.Push(new Utf8WriteFrame(this, 0, rootDefaultNs));

        while (stack.Count > 0)
        {
            ref Utf8WriteFrame frame = ref stack.PeekRef();
            XmlElementNode node = frame.Node;
            int childCount = node.ChildCount;
            if (frame.NextChild >= childCount)
            {
                writer.EndElement();
                stack.Pop();
                continue;
            }

            string defaultNs = frame.DefaultNs;
            XmlNode child = node.GetChildAt(frame.NextChild++);

            switch (child)
            {
                case XmlElementNode childElem:
                    writer.StartElement(FormatQName(childElem._prefix, childElem._localName));
                    string childDefaultNs = WriteUtf8ChildDeclarations(writer, childElem, defaultNs);
                    WriteUtf8Attributes(writer, childElem);
                    if (childElem._children is null)
                        writer.EndElement();
                    else
                        stack.Push(new Utf8WriteFrame(childElem, 0, childDefaultNs));
                    break;
                case XmlTextNode text:
                    writer.Text(text.Value);
                    break;
                case XmlCDataNode cdata:
                    writer.CData(cdata.Value);
                    break;
                case XmlCommentNode comment:
                    writer.Comment(comment.Value);
                    break;
                case XmlProcessingInstructionNode pi:
                    writer.ProcessingInstruction(pi.Target, pi.Data);
                    break;
            }
        }
    }

    private struct Utf8WriteFrame(XmlElementNode node, int nextChild, string defaultNs)
    {
        internal readonly XmlElementNode Node = node;
        internal int NextChild = nextChild;
        internal readonly string DefaultNs = defaultNs;
    }

    private static string FormatQName(string prefix, string localName) =>
        prefix.Length == 0 ? localName : string.Concat(prefix, ":", localName);

    private void WriteUtf8RootDeclarations(Utf8XmlWriter writer, string effectiveDefaultNs, bool outerHasDefaultNs)
    {
        if (effectiveDefaultNs.Length != 0)
            writer.Attribute("xmlns", effectiveDefaultNs);
        else if (outerHasDefaultNs)
            writer.Attribute("xmlns", string.Empty);

        HashSet<string>? emitted = null;
        string? firstPrefix = null;

        void EmitPrefixed(string prefix, string uri)
        {
            if (prefix.Length == 0 || string.Equals(prefix, "xml", StringComparison.Ordinal)) return;
            if (firstPrefix is null)
            {
                firstPrefix = prefix;
            }
            else if (emitted is null)
            {
                if (string.Equals(firstPrefix, prefix, StringComparison.Ordinal)) return;
                emitted = [with(StringComparer.Ordinal), firstPrefix, prefix];
            }
            else if (!emitted.Add(prefix))
            {
                return;
            }
            writer.Attribute(string.Concat("xmlns:", prefix), uri);
        }

        if (_declarations is { } ownDecls)
        {
            for (int i = 0; i < ownDecls.Count; i++)
                EmitPrefixed(ownDecls[i].Key, ownDecls[i].Value);
        }
        if (_prefix.Length != 0)
            EmitPrefixed(_prefix, _namespaceUri);
        // Emit own prefixed attribute bindings before walking ancestors so shadowed ancestor bindings never override them.
        switch (_attributes)
        {
            case XmlAttributeNode singleAttr when singleAttr.Prefix.Length != 0:
                EmitPrefixed(singleAttr.Prefix, singleAttr.NamespaceUri);
                break;
            case List<XmlAttributeNode> attrList:
                for (int i = 0; i < attrList.Count; i++)
                {
                    XmlAttributeNode attr = attrList[i];
                    if (attr.Prefix.Length != 0)
                        EmitPrefixed(attr.Prefix, attr.NamespaceUri);
                }
                break;
        }
        for (XmlElementNode? ancestor = _parent; ancestor is not null; ancestor = ancestor._parent)
        {
            if (ancestor._declarations is { } ancDecls)
            {
                for (int i = 0; i < ancDecls.Count; i++)
                    EmitPrefixed(ancDecls[i].Key, ancDecls[i].Value);
            }
            if (ancestor._prefix.Length != 0)
                EmitPrefixed(ancestor._prefix, ancestor._namespaceUri);
        }
    }

    private static string WriteUtf8ChildDeclarations(Utf8XmlWriter writer, XmlElementNode child, string parentDefaultNs)
    {
        bool explicitDefault = false;
        string childDefaultNs = parentDefaultNs;
        HashSet<string>? declaredPrefixes = null;
        string? firstDeclaredPrefix = null;

        bool TrackPrefix(string prefix)
        {
            if (firstDeclaredPrefix is null)
            {
                firstDeclaredPrefix = prefix;
                return true;
            }
            if (declaredPrefixes is null)
            {
                if (string.Equals(firstDeclaredPrefix, prefix, StringComparison.Ordinal)) return false;
                declaredPrefixes = [with(StringComparer.Ordinal), firstDeclaredPrefix, prefix];
                return true;
            }
            return declaredPrefixes.Add(prefix);
        }

        if (child._declarations is { } decls)
        {
            for (int i = 0; i < decls.Count; i++)
            {
                string p = decls[i].Key;
                string u = decls[i].Value;
                if (p.Length == 0)
                {
                    explicitDefault = true;
                    childDefaultNs = u;
                    if (!string.Equals(u, parentDefaultNs, StringComparison.Ordinal))
                        writer.Attribute("xmlns", u);
                }
                else if (TrackPrefix(p))
                {
                    writer.Attribute(string.Concat("xmlns:", p), u);
                }
            }
        }

        if (!explicitDefault && child._prefix.Length == 0)
        {
            childDefaultNs = child._namespaceUri;
            if (!string.Equals(childDefaultNs, parentDefaultNs, StringComparison.Ordinal))
                writer.Attribute("xmlns", childDefaultNs);
        }
        else if (child._prefix.Length != 0 && !string.Equals(child._prefix, "xml", StringComparison.Ordinal) &&
            TrackPrefix(child._prefix))
        {
            if (!TryLookupPrefixInAncestors(child._parent, child._prefix, out string? existingUri) ||
                !string.Equals(existingUri, child._namespaceUri, StringComparison.Ordinal))
            {
                writer.Attribute(string.Concat("xmlns:", child._prefix), child._namespaceUri);
            }
        }

        // Also ensure prefixed attributes whose binding was shadowed by an ancestor re-declare their actual URI.
        switch (child._attributes)
        {
            case XmlAttributeNode singleAttr when singleAttr.Prefix.Length != 0 &&
                !string.Equals(singleAttr.Prefix, "xml", StringComparison.Ordinal) &&
                TrackPrefix(singleAttr.Prefix):
                if (!TryLookupPrefixInAncestors(child._parent, singleAttr.Prefix, out string? singleUri) ||
                    !string.Equals(singleUri, singleAttr.NamespaceUri, StringComparison.Ordinal))
                    writer.Attribute(string.Concat("xmlns:", singleAttr.Prefix), singleAttr.NamespaceUri);
                break;
            case List<XmlAttributeNode> attrList:
                for (int i = 0; i < attrList.Count; i++)
                {
                    XmlAttributeNode attr = attrList[i];
                    if (attr.Prefix.Length != 0 && !string.Equals(attr.Prefix, "xml", StringComparison.Ordinal) &&
                        TrackPrefix(attr.Prefix))
                    {
                        if (!TryLookupPrefixInAncestors(child._parent, attr.Prefix, out string? existingAttrUri) ||
                            !string.Equals(existingAttrUri, attr.NamespaceUri, StringComparison.Ordinal))
                            writer.Attribute(string.Concat("xmlns:", attr.Prefix), attr.NamespaceUri);
                    }
                }
                break;
        }

        return childDefaultNs;
    }

    private static void WriteUtf8Attributes(Utf8XmlWriter writer, XmlElementNode node)
    {
        switch (node._attributes)
        {
            case null:
                return;
            case XmlAttributeNode single:
                writer.Attribute(FormatQName(single.Prefix, single.LocalName), single.Value);
                return;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    writer.Attribute(FormatQName(attr.Prefix, attr.LocalName), attr.Value);
                }
                return;
        }
    }

    internal void ValidateMappedWriteStart(string name, string ns, int depth, XmlSerializerOptions options)
    {
        if (!string.Equals(_localName, name, options.PropertyNameCaseInsensitive
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !string.Equals(_namespaceUri, ns, StringComparison.Ordinal))
            ThrowHelper.ThrowXmlProcessingException("The captured element does not match the mapped XML member.");
        int remainingDepth = options.MaxDepth - depth;
        if (remainingDepth <= 0 || GetSubtreeDepth(remainingDepth) > remainingDepth)
            ThrowHelper.ThrowXmlProcessingException("The captured element exceeds the XML depth limit.");
    }

    internal XmlElementNode WriteStart(CoreXmlWriter writer, string name, string ns, int depth, XmlSerializerOptions options, bool writeStartElement = true)
    {
        ValidateMappedWriteStart(name, ns, depth, options);
        if (writeStartElement)
            writer.WriteStartElement(_prefix, _localName, _namespaceUri);
        return this;
    }

    [InlineArray(8)]
    private struct InlineWalkFrames
    {
        private WalkFrame _e0;
    }

    internal struct WalkFrame(XmlElementNode node, int nextChild)
    {
        internal XmlElementNode Node = node;
        internal int NextChild = nextChild;
    }

    [InlineArray(8)]
    private struct InlineFastWalkFrames
    {
        private FastWalkFrame _e0;
    }

    private struct FastWalkFrame(XmlElementNode node, int nextChild, string defaultNs)
    {
        internal XmlElementNode Node = node;
        internal int NextChild = nextChild;
        internal string DefaultNs = defaultNs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasOnlySimpleDefaultDeclarations(XmlElementNode node)
    {
        if (node._declarations is not { } decls) return true;
        for (int i = 0; i < decls.Count; i++)
        {
            if (decls[i].Key.Length != 0 || !string.Equals(decls[i].Value, node._namespaceUri, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Writes this element (including its opening and closing tags) directly into <paramref name="sb"/>
    /// when the subtree uses only unprefixed elements, default namespaces, and unqualified attributes.
    /// Returns <see langword="false"/> (leaving <paramref name="sb"/> rewound) on any complex construct so
    /// the caller can fall back to <see cref="Internal.Writer.CoreUtf8XmlWriter"/>.
    /// </summary>
    internal bool TryWriteFastUtf8Element(
        ref Internal.FastUtf8Buffer sb,
        string parentDefaultNamespace,
        XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fifth ||
            options.IsXml11 ||
            options.FrozenNamespaces is { Count: > 0 } ||
            _parent is not null ||
            _prefix.Length != 0 ||
            !HasOnlySimpleDefaultDeclarations(this))
        {
            return false;
        }

        if (!Internal.XmlNameCharacters.IsNCName(_localName, fourthEdition: false) ||
            !AreAttributesSimpleUnqualified(this, int.MaxValue, int.MaxValue))
        {
            return false;
        }

        bool emitRootDefaultNs = !string.Equals(_namespaceUri, parentDefaultNamespace, StringComparison.Ordinal);
        if (emitRootDefaultNs && !Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(_namespaceUri))
            return false;

        int savedLen = sb.Length;
        sb.WriteByte((byte)'<');
        WriteUtf8Name(ref sb, _localName);
        if (emitRootDefaultNs)
        {
            sb.Write(" xmlns=\""u8);
            if (_namespaceUri.Length != 0)
                Internal.FastXmlEscape.WriteAttribute(ref sb, _namespaceUri);
            sb.WriteByte((byte)'"');
        }
        WriteSimpleAttributesToBuffer(ref sb, this);

        if (_children is null)
        {
            sb.Write(" />"u8);
            return true;
        }

        sb.WriteByte((byte)'>');

        InlineFastWalkFrames inlineBuf = default;
        Span<FastWalkFrame> inlineSpan = inlineBuf;
        FastWalkFrame[]? heapStack = null;
        int top = 0;
        inlineSpan[0] = new FastWalkFrame(this, 0, _namespaceUri);

        while (top >= 0)
        {
            ref FastWalkFrame frame = ref (heapStack is not null ? ref heapStack[top] : ref inlineSpan[top]);
            XmlElementNode node = frame.Node;
            int count = node.ChildCount;
            if (frame.NextChild >= count)
            {
                sb.Write("</"u8);
                WriteUtf8Name(ref sb, node._localName);
                sb.WriteByte((byte)'>');
                top--;
                continue;
            }

            XmlNode child = node.GetChildAt(frame.NextChild++);
            switch (child)
            {
                case XmlElementNode childElem:
                    if (childElem._prefix.Length != 0 ||
                        !HasOnlySimpleDefaultDeclarations(childElem) ||
                        !Internal.XmlNameCharacters.IsNCName(childElem._localName, fourthEdition: false) ||
                        !AreAttributesSimpleUnqualified(childElem, int.MaxValue, int.MaxValue))
                    {
                        sb.Length = savedLen;
                        return false;
                    }

                    bool emitChildDefaultNs = !string.Equals(childElem._namespaceUri, frame.DefaultNs, StringComparison.Ordinal);
                    if (emitChildDefaultNs && !Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(childElem._namespaceUri))
                    {
                        sb.Length = savedLen;
                        return false;
                    }

                    sb.WriteByte((byte)'<');
                    WriteUtf8Name(ref sb, childElem._localName);
                    if (emitChildDefaultNs)
                    {
                        sb.Write(" xmlns=\""u8);
                        if (childElem._namespaceUri.Length != 0)
                            Internal.FastXmlEscape.WriteAttribute(ref sb, childElem._namespaceUri);
                        sb.WriteByte((byte)'"');
                    }
                    WriteSimpleAttributesToBuffer(ref sb, childElem);
                    if (childElem._children is null)
                    {
                        sb.Write(" />"u8);
                    }
                    else
                    {
                        sb.WriteByte((byte)'>');
                        top++;
                        if (heapStack is null)
                        {
                            if (top < 8)
                            {
                                inlineSpan[top] = new FastWalkFrame(childElem, 0, childElem._namespaceUri);
                            }
                            else
                            {
                                heapStack = new FastWalkFrame[16];
                                inlineSpan.CopyTo(heapStack);
                                heapStack[top] = new FastWalkFrame(childElem, 0, childElem._namespaceUri);
                            }
                        }
                        else
                        {
                            if (top == heapStack.Length)
                                Array.Resize(ref heapStack, heapStack.Length * 2);
                            heapStack[top] = new FastWalkFrame(childElem, 0, childElem._namespaceUri);
                        }
                    }
                    break;
                case XmlTextNode text:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(text.Value))
                    {
                        sb.Length = savedLen;
                        return false;
                    }
                    Internal.FastXmlEscape.WriteText(ref sb, text.Value);
                    break;
                case XmlCDataNode cdata:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(cdata.Value) ||
                        cdata.Value.Contains('\r', StringComparison.Ordinal) ||
                        cdata.Value.Contains("]]>", StringComparison.Ordinal))
                    {
                        sb.Length = savedLen;
                        return false;
                    }
                    sb.Write("<![CDATA["u8);
                    WriteUtf8Name(ref sb, cdata.Value);
                    sb.Write("]]>"u8);
                    break;
                case XmlCommentNode comment:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(comment.Value) ||
                        comment.Value.Contains('\r', StringComparison.Ordinal) ||
                        comment.Value.Contains("--", StringComparison.Ordinal) ||
                        (comment.Value.Length > 0 && comment.Value[^1] == '-'))
                    {
                        sb.Length = savedLen;
                        return false;
                    }
                    sb.Write("<!--"u8);
                    WriteUtf8Name(ref sb, comment.Value);
                    sb.Write("-->"u8);
                    break;
                case XmlProcessingInstructionNode pi:
                    if (!Internal.XmlNameCharacters.IsNCName(pi.Target, fourthEdition: false) ||
                        string.Equals(pi.Target, "xml", StringComparison.OrdinalIgnoreCase) ||
                        !Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(pi.Data) ||
                        (pi.Data.Length != 0 && pi.Data[0] is ' ' or '\t' or '\n') ||
                        pi.Data.Contains('\r', StringComparison.Ordinal) ||
                        pi.Data.Contains("?>", StringComparison.Ordinal))
                    {
                        sb.Length = savedLen;
                        return false;
                    }
                    sb.Write("<?"u8);
                    WriteUtf8Name(ref sb, pi.Target);
                    if (pi.Data.Length != 0)
                    {
                        sb.WriteByte((byte)' ');
                        WriteUtf8Name(ref sb, pi.Data);
                    }
                    sb.Write("?>"u8);
                    break;
                default:
                    sb.Length = savedLen;
                    return false;
            }
        }

        return true;
    }

    internal void WriteContent(CoreXmlWriter writer)
    {
        if (writer is Internal.Writer.CoreUtf8XmlWriter coreWriter &&
            coreWriter.TryWriteSimpleElementNodeContent(this))
            return;

        WriteRootDeclarationsCore(writer);
        WriteAttributesCore(writer, this);
        if (_children is null) return;

        // Zero-allocation iterative walk for trees up to depth 8; seamlessly spills to heap for deeper trees.
        InlineWalkFrames inlineBuf = default;
        Span<WalkFrame> inlineSpan = inlineBuf;
        WalkFrame[]? heapStack = null;
        int top = 0;
        inlineSpan[0] = new WalkFrame(this, 0);

        while (top >= 0)
        {
            ref WalkFrame frame = ref (heapStack is not null ? ref heapStack[top] : ref inlineSpan[top]);
            XmlElementNode node = frame.Node;
            int count = node.ChildCount;
            if (frame.NextChild >= count)
            {
                if (top > 0) writer.WriteEndElement();
                top--;
                continue;
            }

            XmlNode child = node.GetChildAt(frame.NextChild++);
            switch (child)
            {
                case XmlElementNode childElem:
                    writer.WriteStartElement(childElem._prefix, childElem._localName, childElem._namespaceUri);
                    WriteChildDeclarationsCore(writer, childElem);
                    WriteAttributesCore(writer, childElem);
                    if (childElem._children is null)
                    {
                        writer.WriteEndElement();
                    }
                    else
                    {
                        top++;
                        if (heapStack is null)
                        {
                            if (top < 8)
                            {
                                inlineSpan[top] = new WalkFrame(childElem, 0);
                            }
                            else
                            {
                                heapStack = new WalkFrame[16];
                                inlineSpan.CopyTo(heapStack);
                                heapStack[top] = new WalkFrame(childElem, 0);
                            }
                        }
                        else
                        {
                            if (top == heapStack.Length)
                                Array.Resize(ref heapStack, heapStack.Length * 2);
                            heapStack[top] = new WalkFrame(childElem, 0);
                        }
                    }
                    break;
                case XmlTextNode text:
                    writer.WriteString(text.Value);
                    break;
                case XmlCDataNode cdata:
                    writer.WriteCData(cdata.Value);
                    break;
                case XmlCommentNode comment:
                    writer.WriteComment(comment.Value);
                    break;
                case XmlProcessingInstructionNode pi:
                    writer.WriteProcessingInstruction(pi.Target, pi.Data);
                    break;
            }
        }
    }

    private void WriteRootDeclarationsCore(CoreXmlWriter writer)
    {
        bool hasDefaultDecl = false;
        HashSet<string>? seen = null;
        string? firstPrefix = null;

        bool RecordPrefix(string prefix)
        {
            if (prefix.Length == 0)
            {
                if (hasDefaultDecl) return false;
                hasDefaultDecl = true;
                return true;
            }
            if (firstPrefix is null)
            {
                firstPrefix = prefix;
                return true;
            }
            if (seen is null)
            {
                if (string.Equals(firstPrefix, prefix, StringComparison.Ordinal)) return false;
                seen = [with(StringComparer.Ordinal), firstPrefix, prefix];
                return true;
            }
            return seen.Add(prefix);
        }

        if (_prefix.Length == 0)
        {
            // WriteStartElement("", _localName, _namespaceUri) already established the default namespace on this element.
            hasDefaultDecl = true;
        }

        if (_declarations is { } ownDecls)
        {
            for (int i = 0; i < ownDecls.Count; i++)
            {
                string p = ownDecls[i].Key;
                string u = ownDecls[i].Value;
                if (!RecordPrefix(p)) continue;
                EmitDeclarationCore(writer, this, p, u);
            }
        }

        if (_parent is not null)
        {
            // Attached subtree written standalone: preserve own element and attribute prefix bindings
            // before walking ancestors so shadowed ancestor bindings cannot overwrite them.
            if (_prefix.Length != 0)
                RecordPrefix(_prefix);
            switch (_attributes)
            {
                case XmlAttributeNode singleAttr when singleAttr.Prefix.Length != 0:
                    if (RecordPrefix(singleAttr.Prefix))
                        EmitDeclarationCore(writer, this, singleAttr.Prefix, singleAttr.NamespaceUri);
                    break;
                case List<XmlAttributeNode> attrList:
                    for (int i = 0; i < attrList.Count; i++)
                    {
                        XmlAttributeNode attr = attrList[i];
                        if (attr.Prefix.Length != 0 && RecordPrefix(attr.Prefix))
                            EmitDeclarationCore(writer, this, attr.Prefix, attr.NamespaceUri);
                    }
                    break;
            }
            for (XmlElementNode? ancestor = _parent; ancestor is not null; ancestor = ancestor._parent)
            {
                if (ancestor._declarations is { } ancDecls)
                {
                    for (int i = 0; i < ancDecls.Count; i++)
                    {
                        string p = ancDecls[i].Key;
                        string u = ancDecls[i].Value;
                        if (!RecordPrefix(p)) continue;
                        EmitDeclarationCore(writer, this, p, u);
                    }
                }
                if (ancestor._prefix.Length == 0)
                {
                    if (RecordPrefix(string.Empty))
                        EmitDeclarationCore(writer, this, string.Empty, ancestor._namespaceUri);
                }
                else
                {
                    if (RecordPrefix(ancestor._prefix))
                        EmitDeclarationCore(writer, this, ancestor._prefix, ancestor._namespaceUri);
                }
            }
        }

        // If this root is prefixed and has no default namespace in its effective scope,
        // reset any inherited non-empty default namespace from the outer writer.
        if (!hasDefaultDecl && writer.LookupPrefix(string.Empty) is null)
            writer.WriteAttributeString(string.Empty, "xmlns", Xmlns, string.Empty);
    }

    private static void WriteChildDeclarationsCore(CoreXmlWriter writer, XmlElementNode child)
    {
        if (child._declarations is not { } decls) return;
        for (int i = 0; i < decls.Count; i++)
            EmitDeclarationCore(writer, child, decls[i].Key, decls[i].Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EmitDeclarationCore(CoreXmlWriter writer, XmlElementNode elem, string prefix, string uri)
    {
        if (prefix.Length == 0)
        {
            if (elem._prefix.Length == 0 && string.Equals(uri, elem._namespaceUri, StringComparison.Ordinal))
                return; // Already established by WriteStartElement.
            if (uri.Length == 0 && writer.LookupPrefix(string.Empty) is not null)
                return; // Default namespace is already empty; avoid redundant xmlns="".
            writer.WriteAttributeString(string.Empty, "xmlns", Xmlns, uri);
            return;
        }
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return;
        if (string.Equals(prefix, elem._prefix, StringComparison.Ordinal) &&
            string.Equals(uri, elem._namespaceUri, StringComparison.Ordinal))
            return; // Already established by WriteStartElement.
        writer.WriteAttributeString("xmlns", prefix, Xmlns, uri);
    }

    internal void WriteSimpleUnqualifiedAttributes(CoreXmlWriter writer) => WriteAttributesCore(writer, this);

    internal bool TrySerializeSimpleNoNamespaceContent(int remainingDepth, int maxNameLength, int maxAttributes,
        long remainingBytes, bool spaceBeforeEmptyClose, ref Internal.FastUtf8Buffer sb)
    {
        if (_parent is not null || _declarations is not null || _prefix.Length != 0 || _namespaceUri.Length != 0)
            return false;
        if (!AreAttributesSimpleUnqualified(this, maxNameLength, maxAttributes))
            return false;
        if (_children is null) return true;

        ReadOnlySpan<byte> emptyClose = spaceBeforeEmptyClose ? " />"u8 : "/>"u8;
        InlineWalkFrames inlineBuf = default;
        Span<WalkFrame> inlineSpan = inlineBuf;
        WalkFrame[]? heapStack = null;
        int top = 0;
        inlineSpan[0] = new WalkFrame(this, 0);

        while (top >= 0)
        {
            if (sb.Length > remainingBytes) return false;
            ref WalkFrame frame = ref (heapStack is not null ? ref heapStack[top] : ref inlineSpan[top]);
            XmlElementNode node = frame.Node;
            int count = node.ChildCount;
            if (frame.NextChild >= count)
            {
                if (top > 0)
                {
                    sb.Write("</"u8);
                    WriteUtf8Name(ref sb, node._localName);
                    sb.WriteByte((byte)'>');
                }
                top--;
                continue;
            }

            XmlNode child = node.GetChildAt(frame.NextChild++);
            switch (child)
            {
                case XmlElementNode childElem:
                    if (childElem._prefix.Length != 0 || childElem._namespaceUri.Length != 0 || childElem._declarations is not null)
                        return false;
                    if (childElem._localName.Length > maxNameLength ||
                        !Internal.XmlNameCharacters.IsNCName(childElem._localName, fourthEdition: false))
                        return false;
                    if (top + 1 > remainingDepth)
                        return false;
                    if (!AreAttributesSimpleUnqualified(childElem, maxNameLength, maxAttributes))
                        return false;

                    sb.WriteByte((byte)'<');
                    WriteUtf8Name(ref sb, childElem._localName);
                    WriteSimpleAttributesToBuffer(ref sb, childElem);
                    if (childElem._children is null)
                    {
                        sb.Write(emptyClose);
                    }
                    else
                    {
                        sb.WriteByte((byte)'>');
                        top++;
                        if (heapStack is null)
                        {
                            if (top < 8)
                            {
                                inlineSpan[top] = new WalkFrame(childElem, 0);
                            }
                            else
                            {
                                heapStack = new WalkFrame[16];
                                inlineSpan.CopyTo(heapStack);
                                heapStack[top] = new WalkFrame(childElem, 0);
                            }
                        }
                        else
                        {
                            if (top == heapStack.Length)
                                Array.Resize(ref heapStack, heapStack.Length * 2);
                            heapStack[top] = new WalkFrame(childElem, 0);
                        }
                    }
                    break;
                case XmlTextNode text:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(text.Value))
                        return false;
                    Internal.FastXmlEscape.WriteText(ref sb, text.Value);
                    break;
                case XmlCDataNode cdata:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(cdata.Value) ||
                        cdata.Value.Contains('\r', StringComparison.Ordinal) ||
                        cdata.Value.Contains("]]>", StringComparison.Ordinal))
                        return false;
                    sb.Write("<![CDATA["u8);
                    WriteUtf8Name(ref sb, cdata.Value);
                    sb.Write("]]>"u8);
                    break;
                case XmlCommentNode comment:
                    if (!Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(comment.Value) ||
                        comment.Value.Contains('\r', StringComparison.Ordinal) ||
                        comment.Value.Contains("--", StringComparison.Ordinal) ||
                        (comment.Value.Length > 0 && comment.Value[^1] == '-'))
                        return false;
                    sb.Write("<!--"u8);
                    WriteUtf8Name(ref sb, comment.Value);
                    sb.Write("-->"u8);
                    break;
                case XmlProcessingInstructionNode pi:
                    if (pi.Target.Length > maxNameLength) return false;
                    if (!Internal.XmlNameCharacters.IsNCName(pi.Target, fourthEdition: false) ||
                        string.Equals(pi.Target, "xml", StringComparison.OrdinalIgnoreCase) ||
                        !Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(pi.Data) ||
                        (pi.Data.Length != 0 && pi.Data[0] is ' ' or '\t' or '\n') ||
                        pi.Data.Contains('\r', StringComparison.Ordinal) ||
                        pi.Data.Contains("?>", StringComparison.Ordinal))
                        return false;
                    sb.Write("<?"u8);
                    WriteUtf8Name(ref sb, pi.Target);
                    if (pi.Data.Length != 0)
                    {
                        sb.WriteByte((byte)' ');
                        WriteUtf8Name(ref sb, pi.Data);
                    }
                    sb.Write("?>"u8);
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AreAttributesSimpleUnqualified(XmlElementNode node, int maxNameLength, int maxAttributes)
    {
        switch (node._attributes)
        {
            case null:
                return true;
            case XmlAttributeNode single:
                return maxAttributes >= 1 && single.Prefix.Length == 0 && single.NamespaceUri.Length == 0 &&
                    single.LocalName.Length <= maxNameLength &&
                    !string.Equals(single.LocalName, "xmlns", StringComparison.Ordinal) &&
                    Internal.XmlNameCharacters.IsNCName(single.LocalName, fourthEdition: false) &&
                    Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(single.Value);
            case List<XmlAttributeNode> list:
                if (list.Count > maxAttributes || list.Count > 16) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    if (attr.Prefix.Length != 0 || attr.NamespaceUri.Length != 0 ||
                        attr.LocalName.Length > maxNameLength ||
                        string.Equals(attr.LocalName, "xmlns", StringComparison.Ordinal) ||
                        !Internal.XmlNameCharacters.IsNCName(attr.LocalName, fourthEdition: false) ||
                        !Internal.Utf8XmlPrimitives.HasOnlyValidXmlChars(attr.Value))
                        return false;
                    for (int j = 0; j < i; j++)
                    {
                        if (string.Equals(list[j].LocalName, attr.LocalName, StringComparison.Ordinal))
                            return false;
                    }
                }
                return true;
            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSimpleAttributesToBuffer(ref Internal.FastUtf8Buffer sb, XmlElementNode node)
    {
        switch (node._attributes)
        {
            case null:
                return;
            case XmlAttributeNode single:
                sb.WriteByte((byte)' ');
                WriteUtf8Name(ref sb, single.LocalName);
                sb.Write("=\""u8);
                Internal.FastXmlEscape.WriteAttribute(ref sb, single.Value);
                sb.WriteByte((byte)'"');
                return;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    sb.WriteByte((byte)' ');
                    WriteUtf8Name(ref sb, attr.LocalName);
                    sb.Write("=\""u8);
                    Internal.FastXmlEscape.WriteAttribute(ref sb, attr.Value);
                    sb.WriteByte((byte)'"');
                }
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUtf8Name(ref Internal.FastUtf8Buffer sb, string value)
    {
        ReadOnlySpan<char> chars = value.AsSpan();
        if (chars.Length <= 256)
        {
            Span<byte> dst = sb.GetSpan(chars.Length * 3);
            System.Text.Unicode.Utf8.FromUtf16(chars, dst, out _, out int written, replaceInvalidSequences: false);
            sb.Advance(written);
        }
        else
        {
            int byteCount = Encoding.UTF8.GetByteCount(chars);
            Span<byte> dst = sb.GetSpan(byteCount);
            sb.Advance(Encoding.UTF8.GetBytes(chars, dst));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteAttributesCore(CoreXmlWriter writer, XmlElementNode node)
    {
        switch (node._attributes)
        {
            case null:
                return;
            case XmlAttributeNode single:
                writer.WriteAttributeString(single.Prefix, single.LocalName, single.NamespaceUri, single.Value);
                return;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    writer.WriteAttributeString(attr.Prefix, attr.LocalName, attr.NamespaceUri, attr.Value);
                }
                return;
        }
    }

    // The surrounding streaming serializer owns the root start and end. Walk the live tree
    // directly with zero second-copy Block allocation, yielding text strings separately so
    // large values use the streaming chunker.
    internal struct ContentCursor
    {
        private readonly XmlElementNode _root;
        private WalkFrame[]? _stack;
        private int _top;
        private bool _started;

        internal ContentCursor(XmlElementNode element)
        {
            _root = element;
            _stack = null;
            _top = -1;
            _started = false;
        }

        internal bool WriteNext(CoreXmlWriter writer, out string? text)
        {
            text = null;
            if (!_started)
            {
                _started = true;
                _root.WriteRootDeclarationsCore(writer);
                WriteAttributesCore(writer, _root);
                if (_root._children is not null)
                {
                    _stack = new WalkFrame[8];
                    _stack[0] = new WalkFrame(_root, 0);
                    _top = 0;
                }
                return true;
            }

            if (_top < 0) return false;

            ref WalkFrame frame = ref _stack![_top];
            XmlElementNode node = frame.Node;
            if (frame.NextChild >= node.ChildCount)
            {
                if (_top > 0) writer.WriteEndElement();
                _top--;
                return _top >= 0;
            }

            XmlNode child = node.GetChildAt(frame.NextChild++);
            switch (child)
            {
                case XmlElementNode childElem:
                    writer.WriteStartElement(childElem._prefix, childElem._localName, childElem._namespaceUri);
                    WriteChildDeclarationsCore(writer, childElem);
                    WriteAttributesCore(writer, childElem);
                    if (childElem._children is null)
                    {
                        writer.WriteEndElement();
                    }
                    else
                    {
                        _top++;
                        if (_top == _stack.Length)
                            Array.Resize(ref _stack, _stack.Length * 2);
                        _stack[_top] = new WalkFrame(childElem, 0);
                    }
                    break;
                case XmlTextNode textNode:
                    text = textNode.Value;
                    break;
                case XmlCDataNode cdata:
                    writer.WriteCData(cdata.Value);
                    break;
                case XmlCommentNode comment:
                    writer.WriteComment(comment.Value);
                    break;
                case XmlProcessingInstructionNode pi:
                    writer.WriteProcessingInstruction(pi.Target, pi.Data);
                    break;
            }
            return true;
        }
    }

    // Builds the compact XmlElementNode tree directly in a single pass. No node holds
    // a reference to a reader, transport, namespace stack, or pooled buffer.
    internal sealed class Builder(int maxDepth, long characterLimit)
    {
        // Bounded default node cap (512 Ki nodes = ~50 MiB max heap) preventing dense <a/><a/>...
        // amplification within 16 MiB documents while scaling proportionally when characterLimit is raised.
        internal const int DefaultMaxNodes = 524_288;
        private const long DefaultCharacterCap = 16L * 1024 * 1024;

        private readonly int _maxNodes = characterLimit <= DefaultCharacterCap
            ? DefaultMaxNodes
            : (int)Math.Min(int.MaxValue, Math.Max(DefaultMaxNodes, characterLimit / 32));
        private XmlElementNode? _root;
        private XmlElementNode[] _stack = new XmlElementNode[Math.Min(Math.Max(maxDepth, 4), 16)];
        private int _depth;
        private int _nodeCount;
        private Dictionary<byte[], string>? _uris;
        private long _remaining = characterLimit;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Charge(long count)
        {
            _remaining -= count;
            if (_remaining < 0)
                ThrowHelper.ThrowXmlProcessingException("Captured XML exceeds the character limit.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CountNode()
        {
            if (_nodeCount >= _maxNodes)
                ThrowHelper.ThrowXmlProcessingException("Captured XML exceeds the maximum node count limit.", XmlProcessingFailureKind.MaxSizeExceeded);
            _nodeCount++;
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
            if (++_depth > maxDepth)
                ThrowHelper.ThrowXmlProcessingException("Captured XML exceeds the depth limit.");
            CountNode();
            Charge((long)prefix.Length + local.Length);
            XmlElementNode? parent = _depth > 1 ? _stack[_depth - 2] : null;
            var node = new XmlElementNode(local, ns, prefix, parent);
            if (parent is null)
                _root = node;
            else
                parent.AddChildUnchecked(node);

            if (_depth > _stack.Length)
                Array.Resize(ref _stack, _stack.Length * 2);
            _stack[_depth - 1] = node;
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
                if (prefix.Length == 0 && uri.Length == 0) continue;
                Declaration(prefix, uri);
            }
        }

        internal void Declaration(string prefix, string uri)
        {
            // Charge identically to an xmlns attribute to keep quota behavior consistent.
            Charge(5L + prefix.Length + uri.Length);
            XmlElementNode current = _stack[_depth - 1];
            current.SetDeclarationInternal(prefix, uri);
        }

        internal void Attribute(string prefix, string local, string ns, string value)
        {
            Charge((long)prefix.Length + local.Length + value.Length);
            XmlElementNode current = _stack[_depth - 1];
            if (string.Equals(ns, Xmlns, StringComparison.Ordinal))
            {
                string declPrefix = prefix.Length == 0 ? string.Empty : local;
                current.SetDeclarationInternal(declPrefix, value);
                return;
            }
            CountNode();
            current.AddAttributeUnchecked(new XmlAttributeNode(local, value, ns, prefix, trusted: true));
        }

        internal void Text(string value)
        {
            if (value.Length == 0) return;
            CountNode();
            Charge(value.Length);
            _stack[_depth - 1].AddChildUnchecked(new XmlTextNode(value, trusted: true));
        }

        internal void CData(string value)
        {
            CountNode();
            Charge(value.Length);
            _stack[_depth - 1].AddChildUnchecked(new XmlCDataNode(value, trusted: true));
        }

        internal void Comment(string value)
        {
            CountNode();
            Charge(value.Length);
            _stack[_depth - 1].AddChildUnchecked(new XmlCommentNode(value, trusted: true));
        }

        internal void ProcessingInstruction(string target, string data)
        {
            CountNode();
            Charge((long)target.Length + data.Length);
            _stack[_depth - 1].AddChildUnchecked(new XmlProcessingInstructionNode(target, data, trusted: true));
        }

        internal bool End()
        {
            XmlElementNode closing = _stack[--_depth];
            _stack[_depth] = null!;
            if (_depth == 0) return true;
            XmlElementNode parent = _stack[_depth - 1];
            int candidate = closing._maxRelativeDepth + 1;
            if (candidate > parent._maxRelativeDepth)
                parent._maxRelativeDepth = candidate;
            return false;
        }

        internal XmlElementNode Finish() => _root!;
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

    internal static XmlElementNode ReadSnapshot(CoreXmlReader reader, XmlSerializerOptions options, ref long? namespaceBudget, int currentDepth = -1)
    {
        long remaining = namespaceBudget ?? throw new NotSupportedException(
            "An ordered subtree cannot be captured during structural union classifier replay.");
        if (reader.NodeType != CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException("Expected an XML element.");
        int effectiveDepth = currentDepth >= 0 ? currentDepth : Math.Max(0, reader.Depth);
        int remainingDepth = options.MaxDepth - effectiveDepth;
        if (remainingDepth <= 0)
            ThrowHelper.ThrowXmlProcessingException(
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        var builder = new XmlElementNode.Builder(remainingDepth, options.MaxCharactersInDocument);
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
                        if (scope.Count > 0)
                        {
                            foreach ((string prefix, string uri) in scope)
                                if (prefix is not ("xml" or "xmlns") && uri.Length != 0)
                                    XmlElementNode.Builder.ChargeBinding(ref remaining, prefix.Length, uri.Length);
                            namespaceBudget = remaining;
                            builder.RootBindings(scope);
                        }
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
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    builder.Text(reader.Value);
                    break;
                case CoreXmlNodeType.CDATA:
                    builder.CData(reader.Value);
                    break;
                case CoreXmlNodeType.Comment:
                    builder.Comment(reader.Value);
                    break;
                case CoreXmlNodeType.ProcessingInstruction:
                    builder.ProcessingInstruction(reader.Name, reader.Value);
                    break;
                case CoreXmlNodeType.EndElement:
                    complete = builder.End();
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

    [InlineArray(4)]
    private struct InlineStagedAttrs
    {
        private (string Name, string Value) _e0;
    }

    [InlineArray(8)]
    private struct InlineDefaultNsStack
    {
        private string _e0;
    }

    /// <summary>
    /// Fast direct UTF-8 pull-reader path for unprefixed <see cref="XmlElementNode"/> slices (zero pooled copy,
    /// zero <see cref="Internal.Reader.Utf8CoreXmlReader"/> allocation, zero wrapper tag). Returns
    /// <see langword="false"/> without mutating <paramref name="namespaceBudget"/> on any prefixed name,
    /// prefixed namespace declaration, reserved namespace URI, or non-5e edition so the caller falls back
    /// cleanly to <see cref="Internal.Reader.Utf8CoreXmlReader"/> + <see cref="ReadSnapshot"/>.
    /// </summary>
    internal static bool TryReadFastUtf8Snapshot(
        ReadOnlySpan<byte> elementUtf8,
        KeyValuePair<string, string>[]? ancestorNamespaces,
        int remainingMaxDepth,
        XmlSerializerOptions options,
        ref long namespaceBudget,
        out XmlElementNode? result)
    {
        result = null;
        if (elementUtf8.IsEmpty ||
            elementUtf8[0] != (byte)'<' ||
            !options.HasDefaultReadSecurityOptions ||
            options.XmlEdition != Xml10Edition.Fifth ||
            options.IsXml11 ||
            remainingMaxDepth <= 0 ||
            remainingMaxDepth > 4096)
        {
            return false;
        }

        // Enforce the same name-length, ordinary-attribute, and namespace-declaration quotas as
        // Utf8CoreXmlReader so the unprefixed fast path never bypasses serializer limits.
        var readerOpts = new Utf8XmlReaderOptions
        {
            Edition = Xml10Edition.Fifth,
            MaxDepth = remainingMaxDepth,
            MaxNameLength = Internal.Reader.Utf8CoreXmlReader.MaxNameBytes,
            MaxAttributes = Internal.Reader.Utf8CoreXmlReader.MaxOrdinaryAttributes,
            MaxNamespaceDeclarations = Internal.Reader.ReaderNamespaceContext.DefaultMaxActiveBindings,
        };
        var reader = new Utf8XmlReader(elementUtf8, isFinalBlock: true, new Utf8XmlReaderState(readerOpts));
        var builder = new XmlElementNode.Builder(remainingMaxDepth, options.MaxCharactersInDocument);

        string inheritedDefaultNs = string.Empty;
        if (ancestorNamespaces is not null)
        {
            for (int i = 0; i < ancestorNamespaces.Length; i++)
            {
                if (ancestorNamespaces[i].Key.Length == 0)
                {
                    inheritedDefaultNs = ancestorNamespaces[i].Value;
                    break;
                }
            }
        }

        InlineDefaultNsStack inlineNsStack = default;
        Span<string> nsSpan = inlineNsStack;
        string[]? heapNsStack = null;
        int depth = 0;

        string? pendingLocal = null;
        bool hasExplicitDefaultNs = false;
        string explicitDefaultNs = string.Empty;
        InlineStagedAttrs inlineAttrs = default;
        Span<(string Name, string Value)> attrSpan = inlineAttrs;
        List<(string Name, string Value)>? overflowAttrs = null;
        int attrCount = 0;

        bool seenRoot = false;
        bool completedRoot = false;
        long tentativeBudget = namespaceBudget;

        void CommitPendingStart(Span<string> curNsSpan, Span<(string Name, string Value)> curAttrSpan)
        {
            if (pendingLocal is null) return;

            bool isRoot = !seenRoot;
            string parentDefaultNs = depth == 0
                ? inheritedDefaultNs
                : (heapNsStack is not null ? heapNsStack[depth - 1] : curNsSpan[depth - 1]);
            string elemDefaultNs = hasExplicitDefaultNs ? explicitDefaultNs : parentDefaultNs;

            if (isRoot)
            {
                // Charge effective root bindings identically to ReadSnapshot (which uses GetNamespacesInScope(ExcludeXml)).
                if (ancestorNamespaces is not null)
                {
                    for (int i = 0; i < ancestorNamespaces.Length; i++)
                    {
                        string p = ancestorNamespaces[i].Key;
                        string u = ancestorNamespaces[i].Value;
                        if (p.Length == 0 || p is "xml" or "xmlns" || u.Length == 0) continue;
                        XmlElementNode.Builder.ChargeBinding(ref tentativeBudget, p.Length, u.Length);
                    }
                }
                if (elemDefaultNs.Length != 0)
                    XmlElementNode.Builder.ChargeBinding(ref tentativeBudget, 0, elemDefaultNs.Length);

                builder.Start(string.Empty, pendingLocal, elemDefaultNs);
                if (ancestorNamespaces is not null)
                {
                    for (int i = 0; i < ancestorNamespaces.Length; i++)
                    {
                        string p = ancestorNamespaces[i].Key;
                        string u = ancestorNamespaces[i].Value;
                        if (p.Length == 0 || p is "xml" or "xmlns" || u.Length == 0) continue;
                        builder.Declaration(p, u);
                    }
                }
                if (elemDefaultNs.Length != 0)
                    builder.Declaration(string.Empty, elemDefaultNs);
                seenRoot = true;
            }
            else
            {
                builder.Start(string.Empty, pendingLocal, elemDefaultNs);
                if (hasExplicitDefaultNs)
                    builder.Declaration(string.Empty, explicitDefaultNs);
            }

            if (attrCount > 0)
            {
                int inlineN = Math.Min(attrCount, 4);
                for (int i = 0; i < inlineN; i++)
                    builder.Attribute(string.Empty, curAttrSpan[i].Name, string.Empty, curAttrSpan[i].Value);
                if (overflowAttrs is not null)
                {
                    for (int i = 0; i < overflowAttrs.Count; i++)
                        builder.Attribute(string.Empty, overflowAttrs[i].Name, string.Empty, overflowAttrs[i].Value);
                    overflowAttrs.Clear();
                }
            }

            if (heapNsStack is null)
            {
                if (depth < 8)
                {
                    curNsSpan[depth] = elemDefaultNs;
                }
                else
                {
                    heapNsStack = new string[16];
                    curNsSpan.CopyTo(heapNsStack);
                    heapNsStack[depth] = elemDefaultNs;
                }
            }
            else
            {
                if (depth == heapNsStack.Length)
                    Array.Resize(ref heapNsStack, heapNsStack.Length * 2);
                heapNsStack[depth] = elemDefaultNs;
            }

            depth++;
            pendingLocal = null;
            hasExplicitDefaultNs = false;
            explicitDefaultNs = string.Empty;
            attrCount = 0;
        }

        try
        {
            while (reader.Read())
            {
                if (completedRoot)
                    return false;

                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        CommitPendingStart(nsSpan, attrSpan);
                        if (!reader.PrefixSpan.IsEmpty || reader.LocalNameSpan.SequenceEqual("xmlns"u8))
                            return false;
                        pendingLocal = reader.GetLocalName();
                        hasExplicitDefaultNs = false;
                        explicitDefaultNs = string.Empty;
                        attrCount = 0;
                        break;

                    case XmlTokenType.Attribute:
                        if (!reader.PrefixSpan.IsEmpty)
                            return false;
                        if (reader.LocalNameSpan.SequenceEqual("xmlns"u8))
                        {
                            string uri = reader.GetString();
                            if (string.Equals(uri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                                string.Equals(uri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
                            {
                                return false;
                            }
                            hasExplicitDefaultNs = true;
                            explicitDefaultNs = uri;
                        }
                        else
                        {
                            string attrName = reader.GetLocalName();
                            string attrVal = reader.GetString();
                            if (attrCount < 4)
                                attrSpan[attrCount] = (attrName, attrVal);
                            else
                                (overflowAttrs ??= []).Add((attrName, attrVal));
                            attrCount++;
                        }
                        break;

                    case XmlTokenType.EndElement:
                        CommitPendingStart(nsSpan, attrSpan);
                        depth--;
                        if (builder.End())
                            completedRoot = true;
                        break;

                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.Text(reader.GetString());
                        break;

                    case XmlTokenType.CData:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.CData(reader.GetString());
                        break;

                    case XmlTokenType.Comment:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.Comment(reader.GetString());
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        if (!reader.PrefixSpan.IsEmpty || reader.NameSpan.IndexOf((byte)':') >= 0)
                            return false;
                        builder.ProcessingInstruction(reader.GetLocalName(), reader.GetString());
                        break;

                    default:
                        return false;
                }
            }
        }
        catch (FormatException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        if (!completedRoot)
            return false;

        namespaceBudget = tentativeBudget;
        result = builder.Finish();
        return true;
    }

    /// <summary>
    /// Fast direct UTF-8 pull-reader path for standalone <see cref="XmlElementNode.Parse(ReadOnlySpan{byte}, XmlSerializerOptions?)"/>
    /// documents (zero pooled copy, zero <see cref="Internal.Reader.Utf8CoreXmlReader"/> allocation).
    /// Returns <see langword="false"/> on DTDs, non-UTF-8/unsupported declarations, XML 1.1, fourth-edition mode,
    /// prefixed names/declarations, reserved URIs, <c>MaxCharactersInDocument</c> excess, or parse failures so the
    /// caller falls back cleanly to <see cref="Internal.Reader.Utf8CoreXmlReader"/> / <see cref="Internal.Reader.Utf16ConformanceXmlReader"/>.
    /// </summary>
    internal static bool TryParseFastUtf8Document(
        ReadOnlySpan<byte> utf8Xml,
        XmlSerializerOptions options,
        out XmlElementNode? result)
    {
        result = null;
        if (utf8Xml.IsEmpty ||
            !options.HasDefaultReadSecurityOptions ||
            options.AllowDtd ||
            options.IsXml11 ||
            options.XmlEdition != Xml10Edition.Fifth ||
            options.MaxDepth is <= 0 or > 4096)
        {
            return false;
        }

        if (Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options) == Internal.XmlByteRouteKind.ConformanceFallback)
            return false;

        ReadOnlySpan<byte> payload = utf8Xml.Length >= 3 && utf8Xml[0] == 0xEF && utf8Xml[1] == 0xBB && utf8Xml[2] == 0xBF
            ? utf8Xml[3..]
            : utf8Xml;
        long maxChars = options.MaxCharactersInDocument;
        if (payload.Length > maxChars)
        {
            if ((maxChars <= long.MaxValue / 3 && payload.Length > maxChars * 3L) ||
                !System.Text.Unicode.Utf8.IsValid(payload) ||
                XmlEncoding.CountUtf16Chars(payload) > maxChars)
            {
                return false;
            }
        }

        var readerOpts = new Utf8XmlReaderOptions
        {
            Edition = Xml10Edition.Fifth,
            Version = XmlVersion.Xml10,
            MaxDepth = options.MaxDepth,
            MaxNameLength = Internal.Reader.Utf8CoreXmlReader.MaxNameBytes,
            MaxAttributes = Internal.Reader.Utf8CoreXmlReader.MaxOrdinaryAttributes,
            MaxNamespaceDeclarations = Internal.Reader.Utf8CoreXmlReader.MaxOrdinaryAttributes,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOpts));
        var builder = new XmlElementNode.Builder(options.MaxDepth, maxChars);

        InlineDefaultNsStack inlineNsStack = default;
        Span<string> nsSpan = inlineNsStack;
        string[]? heapNsStack = null;
        int depth = 0;

        string? pendingLocal = null;
        bool hasExplicitDefaultNs = false;
        string explicitDefaultNs = string.Empty;
        InlineStagedAttrs inlineAttrs = default;
        Span<(string Name, string Value)> attrSpan = inlineAttrs;
        List<(string Name, string Value)>? overflowAttrs = null;
        int attrCount = 0;

        bool seenRoot = false;
        bool completedRoot = false;
        long namespaceBudget = maxChars;

        void CommitPendingStart(Span<string> curNsSpan, Span<(string Name, string Value)> curAttrSpan)
        {
            if (pendingLocal is null) return;

            bool isRoot = !seenRoot;
            string parentDefaultNs = depth == 0
                ? string.Empty
                : (heapNsStack is not null ? heapNsStack[depth - 1] : curNsSpan[depth - 1]);
            string elemDefaultNs = hasExplicitDefaultNs ? explicitDefaultNs : parentDefaultNs;

            if (isRoot)
            {
                if (elemDefaultNs.Length != 0)
                {
                    XmlElementNode.Builder.ChargeBinding(ref namespaceBudget, 0, elemDefaultNs.Length);
                    builder.Start(string.Empty, pendingLocal, elemDefaultNs);
                    builder.Declaration(string.Empty, elemDefaultNs);
                }
                else
                {
                    builder.Start(string.Empty, pendingLocal, string.Empty);
                }
                seenRoot = true;
            }
            else
            {
                builder.Start(string.Empty, pendingLocal, elemDefaultNs);
                if (hasExplicitDefaultNs)
                    builder.Declaration(string.Empty, explicitDefaultNs);
            }

            if (attrCount > 0)
            {
                int inlineN = Math.Min(attrCount, 4);
                for (int i = 0; i < inlineN; i++)
                    builder.Attribute(string.Empty, curAttrSpan[i].Name, string.Empty, curAttrSpan[i].Value);
                if (overflowAttrs is not null)
                {
                    for (int i = 0; i < overflowAttrs.Count; i++)
                        builder.Attribute(string.Empty, overflowAttrs[i].Name, string.Empty, overflowAttrs[i].Value);
                    overflowAttrs.Clear();
                }
            }

            if (heapNsStack is null)
            {
                if (depth < 8)
                {
                    curNsSpan[depth] = elemDefaultNs;
                }
                else
                {
                    heapNsStack = new string[16];
                    curNsSpan.CopyTo(heapNsStack);
                    heapNsStack[depth] = elemDefaultNs;
                }
            }
            else
            {
                if (depth == heapNsStack.Length)
                    Array.Resize(ref heapNsStack, heapNsStack.Length * 2);
                heapNsStack[depth] = elemDefaultNs;
            }

            depth++;
            pendingLocal = null;
            hasExplicitDefaultNs = false;
            explicitDefaultNs = string.Empty;
            attrCount = 0;
        }

        try
        {
            while (reader.Read())
            {
                if (completedRoot)
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.Whitespace:
                        case XmlTokenType.Comment:
                            continue;
                        case XmlTokenType.ProcessingInstruction:
                            if (!reader.PrefixSpan.IsEmpty || reader.NameSpan.IndexOf((byte)':') >= 0)
                                return false;
                            continue;
                        default:
                            return false;
                    }
                }

                switch (reader.TokenType)
                {
                    case XmlTokenType.XmlDeclaration:
                        if (seenRoot || pendingLocal is not null)
                            return false;
                        break;

                    case XmlTokenType.StartElement:
                        CommitPendingStart(nsSpan, attrSpan);
                        if (!reader.PrefixSpan.IsEmpty || reader.LocalNameSpan.SequenceEqual("xmlns"u8))
                            return false;
                        pendingLocal = reader.GetLocalName();
                        hasExplicitDefaultNs = false;
                        explicitDefaultNs = string.Empty;
                        attrCount = 0;
                        break;

                    case XmlTokenType.Attribute:
                        if (!reader.PrefixSpan.IsEmpty)
                            return false;
                        if (reader.LocalNameSpan.SequenceEqual("xmlns"u8))
                        {
                            string uri = reader.GetString();
                            if (string.Equals(uri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                                string.Equals(uri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
                            {
                                return false;
                            }
                            hasExplicitDefaultNs = true;
                            explicitDefaultNs = uri;
                        }
                        else
                        {
                            string attrName = reader.GetLocalName();
                            string attrVal = reader.GetString();
                            if (attrCount < 4)
                                attrSpan[attrCount] = (attrName, attrVal);
                            else
                                (overflowAttrs ??= []).Add((attrName, attrVal));
                            attrCount++;
                        }
                        break;

                    case XmlTokenType.EndElement:
                        CommitPendingStart(nsSpan, attrSpan);
                        depth--;
                        if (builder.End())
                            completedRoot = true;
                        break;

                    case XmlTokenType.Text:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.Text(reader.GetString());
                        break;

                    case XmlTokenType.Whitespace:
                        if (!seenRoot && pendingLocal is null)
                            continue;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.Text(reader.GetString());
                        break;

                    case XmlTokenType.CData:
                        if (!seenRoot && pendingLocal is null)
                            return false;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.CData(reader.GetString());
                        break;

                    case XmlTokenType.Comment:
                        if (!seenRoot && pendingLocal is null)
                            continue;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.Comment(reader.GetString());
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        if (!reader.PrefixSpan.IsEmpty || reader.NameSpan.IndexOf((byte)':') >= 0)
                            return false;
                        if (!seenRoot && pendingLocal is null)
                            continue;
                        CommitPendingStart(nsSpan, attrSpan);
                        builder.ProcessingInstruction(reader.GetLocalName(), reader.GetString());
                        break;

                    default:
                        return false;
                }
            }
        }
        catch (FormatException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            return false;
        }

        if (!completedRoot)
            return false;

        result = builder.Finish();
        return true;
    }
}
