using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Nodes;

/// <summary>Represents an XML declaration (<c>&lt;?xml version="1.0" encoding="..." standalone="..."?&gt;</c>).</summary>
public sealed class XmlDeclarationNode
{
    /// <summary>Gets the XML version (for example <c>"1.0"</c>).</summary>
    public string Version { get; }

    /// <summary>Gets the optional declared character encoding, or <see langword="null"/>.</summary>
    public string? Encoding { get; }

    /// <summary>Gets the optional standalone flag (<c>"yes"</c> or <c>"no"</c>), or <see langword="null"/>.</summary>
    public string? Standalone { get; }

    /// <summary>Initializes an <see cref="XmlDeclarationNode"/>.</summary>
    public XmlDeclarationNode(string version = "1.0", string? encoding = null, string? standalone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (!string.Equals(version, "1.0", StringComparison.Ordinal) &&
            !string.Equals(version, "1.1", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unsupported XML declaration version '{version}'.", nameof(version));
        }

        if (encoding is not null)
        {
            if (!IsValidEncName(encoding))
                throw new ArgumentException($"Invalid XML declaration encoding '{encoding}'.", nameof(encoding));
        }

        if (standalone is not null &&
            !string.Equals(standalone, "yes", StringComparison.Ordinal) &&
            !string.Equals(standalone, "no", StringComparison.Ordinal))
        {
            throw new ArgumentException("XML declaration standalone attribute must be 'yes' or 'no'.", nameof(standalone));
        }

        Version = version;
        Encoding = encoding;
        Standalone = standalone;
    }

    internal string FormatDeclaration()
    {
        var sb = new StringBuilder(64);
        sb.Append("<?xml version=\"").Append(Version).Append('"');
        if (Encoding is not null)
            sb.Append(" encoding=\"").Append(Encoding).Append('"');
        if (Standalone is not null)
            sb.Append(" standalone=\"").Append(Standalone).Append('"');
        sb.Append("?>");
        return sb.ToString();
    }

    private static bool IsValidEncName(string encoding)
    {
        if (encoding.Length == 0)
            return false;
        char first = encoding[0];
        if (first is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
            return false;
        for (int i = 1; i < encoding.Length; i++)
        {
            char c = encoding[i];
            if (c is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-'))
                return false;
        }
        return true;
    }
}

/// <summary>
/// An owned, editable XML document preserving an optional <see cref="XmlDeclarationNode"/>,
/// prolog comments and processing instructions, a single <see cref="Root"/> element, and epilog comments and processing instructions.
/// </summary>
public sealed class XmlDocumentNode
{
    private const int MaxContentNestingDepth = 64;
    private readonly List<XmlNode> _nodes = [];
    private XmlElementNode? _root;

    /// <summary>Gets or sets the optional XML declaration.</summary>
    public XmlDeclarationNode? Declaration { get; set; }

    /// <summary>Gets the document's root element, or <see langword="null"/> if none is present.</summary>
    public XmlElementNode? Root => _root;

    /// <summary>Gets the ordered document-level nodes (prolog comments/PIs, optional root element, epilog comments/PIs).</summary>
    public IReadOnlyList<XmlNode> Nodes => _nodes;

    /// <summary>Creates an empty <see cref="XmlDocumentNode"/>.</summary>
    public XmlDocumentNode()
    {
    }

    /// <summary>Creates an <see cref="XmlDocumentNode"/> with the specified content items (declaration, comments, PIs, and at most one root element).</summary>
    public XmlDocumentNode(params ReadOnlySpan<object?> content) =>
        Add(content);

    /// <summary>Creates an <see cref="XmlDocumentNode"/> with an explicit declaration and content items.</summary>
    public XmlDocumentNode(XmlDeclarationNode? declaration, params ReadOnlySpan<object?> content)
    {
        Declaration = declaration;
        Add(content);
    }

    /// <summary>Parses a UTF-8 XML document into an owned <see cref="XmlDocumentNode"/> preserving declaration, prolog, root, and epilog.</summary>
    public static XmlDocumentNode Parse(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions? options = null)
    {
        options = XmlSerializer.PrepareOptions(options);
        if (XmlSerializer.IsByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.XmlByteReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ParseFromReader(byteReader, options);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(rented); }
        }
        using var stream = new MemoryStream(utf8Xml.ToArray(), writable: false);
        return Parse(stream, options);
    }

    /// <summary>Parses an XML string into an owned <see cref="XmlDocumentNode"/> preserving declaration, prolog, root, and epilog.</summary>
    public static XmlDocumentNode Parse(string xml, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        options = XmlSerializer.PrepareOptions(options);
        using var text = new StringReader(xml);
        using CoreXmlReader reader = options.CreateReader(text);
        return ParseFromReader(reader, options);
    }

    /// <summary>Parses an XML stream into an owned <see cref="XmlDocumentNode"/> without closing the stream.</summary>
    public static XmlDocumentNode Parse(Stream utf8Xml, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = XmlSerializer.PrepareOptions(options);
        using CoreXmlReader reader = options.CreateReader(utf8Xml);
        return ParseFromReader(reader, options);
    }

    /// <summary>Appends document-level content items (declaration, comments, processing instructions, or a single root element).</summary>
    public void Add(params ReadOnlySpan<object?> content)
    {
        int idx = -1;
        for (int i = 0; i < content.Length; i++)
            AddSingleItem(content[i], ref idx, depth: 0);
    }

    /// <summary>Prepends document-level content items before existing document nodes.</summary>
    public void AddFirst(params ReadOnlySpan<object?> content)
    {
        int idx = 0;
        for (int i = 0; i < content.Length; i++)
            AddSingleItem(content[i], ref idx, depth: 0);
    }

    /// <summary>Removes all document-level nodes (including <see cref="Root"/>).</summary>
    public void RemoveNodes()
    {
        if (_root is not null)
        {
            _root._document = null;
            _root = null;
        }
        _nodes.Clear();
    }

    /// <summary>Creates an independent deep copy of this document.</summary>
    public XmlDocumentNode Clone()
    {
        var copy = new XmlDocumentNode
        {
            Declaration = Declaration is { } d ? new XmlDeclarationNode(d.Version, d.Encoding, d.Standalone) : null,
        };
        for (int i = 0; i < _nodes.Count; i++)
        {
            XmlNode n = _nodes[i];
            if (n is XmlElementNode el)
            {
                XmlElementNode cloned = el.Clone();
                cloned._document = copy;
                copy._root = cloned;
                copy._nodes.Add(cloned);
            }
            else
            {
                copy._nodes.Add(n);
            }
        }
        return copy;
    }

    /// <summary>Returns <see cref="Root"/> if its expanded name matches <paramref name="name"/>, or <see langword="null"/>.</summary>
    public XmlElementNode? Element(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _root is not null &&
            string.Equals(_root.LocalName, name.Name, StringComparison.Ordinal) &&
            string.Equals(_root.NamespaceUri, name.Namespace, StringComparison.Ordinal)
            ? _root
            : null;
    }

    /// <summary>Enumerates the root element if present.</summary>
    public IEnumerable<XmlElementNode> Elements()
    {
        if (_root is not null)
            yield return _root;
    }

    /// <summary>Enumerates the root element if its expanded name matches <paramref name="name"/>.</summary>
    public IEnumerable<XmlElementNode> Elements(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ElementsCore(name);
    }

    private IEnumerable<XmlElementNode> ElementsCore(XmlExpandedName name)
    {
        if (Element(name) is { } matched)
            yield return matched;
    }

    /// <summary>Enumerates the root element and all of its descendants in document order.</summary>
    public IEnumerable<XmlElementNode> Descendants() =>
        _root is null ? [] : _root.DescendantsAndSelf();

    /// <summary>Enumerates the root element and descendants matching <paramref name="name"/> in document order.</summary>
    public IEnumerable<XmlElementNode> Descendants(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _root is null ? [] : _root.DescendantsAndSelf(name);
    }

    /// <summary>Writes the document nodes into a <see cref="CoreXmlWriter"/>.</summary>
    public void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        for (int i = 0; i < _nodes.Count; i++)
            _nodes[i].WriteTo(writer);
    }

    /// <summary>Writes the document nodes into a <see cref="Utf8XmlWriter"/>.</summary>
    public void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (Declaration is { } decl)
        {
            if (decl.Encoding is not null && !string.Equals(decl.Encoding, "utf-8", StringComparison.OrdinalIgnoreCase))
                ThrowHelper.ThrowInvalidOperationException("Utf8XmlWriter only supports UTF-8 XML declarations.");
            bool? standalone = decl.Standalone is null ? null : string.Equals(decl.Standalone, "yes", StringComparison.Ordinal);
            writer.Xml10Declaration(decl.Version, decl.Encoding is not null, standalone);
        }
        for (int i = 0; i < _nodes.Count; i++)
            _nodes[i].WriteTo(writer);
    }

    /// <summary>Serializes this document (including its <see cref="Declaration"/> if set) to an XML string.</summary>
    public string ToXmlString(XmlSerializerOptions? options = null)
    {
        options = XmlSerializer.PrepareOptions(options);
        if (_root is not null && _root.GetSubtreeDepth(options.MaxDepth) > options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException("The element subtree exceeds the XML depth limit.");

        var sb = new StringBuilder();
        if (Declaration is { } decl)
        {
            sb.Append(decl.FormatDeclaration());
            if (options.WriteIndented && _nodes.Count > 0)
                sb.Append('\n');
        }

        using var text = new StringWriter(sb, CultureInfo.InvariantCulture);
        using (CoreXmlWriter writer = options.CreateCandidateWriter(text))
        {
            WriteTo(writer);
            writer.Flush();
        }
        return sb.ToString();
    }

    /// <summary>Deserializes <see cref="Root"/> into <typeparamref name="T"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlSerializerOptions? options = null) =>
        RequireRoot().Deserialize<T>(options);

    /// <summary>Deserializes <see cref="Root"/> into <typeparamref name="T"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public T? Deserialize<T>(XmlSerializerContext context) =>
        RequireRoot().Deserialize<T>(context);

    /// <summary>Compares two <see cref="XmlDocumentNode"/> instances for structural equality (ignoring declaration metadata).</summary>
    public static bool DeepEquals(XmlDocumentNode? left, XmlDocumentNode? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (left._nodes.Count != right._nodes.Count)
            return false;
        for (int i = 0; i < left._nodes.Count; i++)
        {
            if (!XmlNode.DeepEquals(left._nodes[i], right._nodes[i]))
                return false;
        }
        return true;
    }

    internal bool RemoveNodeInternal(XmlNode node)
    {
        int idx = _nodes.IndexOf(node);
        if (idx < 0)
            return false;
        _nodes.RemoveAt(idx);
        if (ReferenceEquals(node, _root))
        {
            _root._document = null;
            _root = null;
        }
        return true;
    }

    internal void InsertRelativeTo(XmlElementNode anchor, ReadOnlySpan<object?> content, bool after)
    {
        int idx = _nodes.IndexOf(anchor);
        if (idx < 0)
            ThrowHelper.ThrowInvalidOperationException("Element is not attached to this document.");
        int insertIdx = after ? idx + 1 : idx;
        for (int i = 0; i < content.Length; i++)
            AddSingleItem(content[i], ref insertIdx, depth: 0);
    }

    internal void ReplaceNode(XmlElementNode anchor, ReadOnlySpan<object?> content)
    {
        int idx = _nodes.IndexOf(anchor);
        if (idx < 0)
            ThrowHelper.ThrowInvalidOperationException("Element is not attached to this document.");

        // Validate and materialize replacement nodes before detaching anchor so failures leave the document intact.
        var staged = new List<XmlNode>(content.Length);
        XmlElementNode? newRoot = null;
        XmlDeclarationNode? newDecl = Declaration;
        for (int i = 0; i < content.Length; i++)
            StageReplacementItem(content[i], staged, ref newRoot, ref newDecl, depth: 0);

        _nodes.RemoveAt(idx);
        anchor._document = null;
        _root = null;
        Declaration = newDecl;

        for (int i = 0; i < staged.Count; i++)
        {
            XmlNode node = staged[i];
            if (node is XmlElementNode elem)
            {
                elem._document = this;
                _root = elem;
            }
            _nodes.Insert(idx + i, node);
        }
    }

    private static void StageReplacementItem(object? item, List<XmlNode> staged, ref XmlElementNode? newRoot, ref XmlDeclarationNode? newDecl, int depth)
    {
        if (item is null)
            return;
        if (item is XmlDeclarationNode decl)
        {
            newDecl = decl;
            return;
        }
        if (item is XmlElementNode elem)
        {
            if (newRoot is not null)
                ThrowHelper.ThrowInvalidOperationException("An XML document cannot contain multiple root elements.");
            XmlElementNode toAttach = elem.Parent is not null || elem._document is not null ? elem.Clone() : elem;
            newRoot = toAttach;
            staged.Add(toAttach);
            return;
        }
        if (item is XmlCommentNode or XmlProcessingInstructionNode)
        {
            staged.Add((XmlNode)item);
            return;
        }
        if (item is XmlElementView elemView)
        {
            if (newRoot is not null)
                ThrowHelper.ThrowInvalidOperationException("An XML document cannot contain multiple root elements.");
            XmlElementNode converted = elemView.ToElementNode();
            newRoot = converted;
            staged.Add(converted);
            return;
        }
        if (item is XmlNodeView nodeView)
        {
            if (nodeView.Kind == XmlDomNodeKind.Element)
            {
                StageReplacementItem(nodeView.AsElement(), staged, ref newRoot, ref newDecl, depth);
                return;
            }
            if (nodeView.Kind is XmlDomNodeKind.Comment or XmlDomNodeKind.ProcessingInstruction)
            {
                staged.Add(XmlElementNode.ConvertNodeView(nodeView));
                return;
            }
            ThrowHelper.ThrowInvalidOperationException("Only elements, comments, and processing instructions are permitted at document root level.");
            return;
        }
        if (item is string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return;
            ThrowHelper.ThrowInvalidOperationException("Non-whitespace text is not permitted at document root level.");
            return;
        }
        if (item is IEnumerable enumerable)
        {
            if (depth >= MaxContentNestingDepth)
                ThrowHelper.ThrowInvalidOperationException("Functional content enumeration exceeds the maximum nesting depth.");
            foreach (object? child in enumerable)
                StageReplacementItem(child, staged, ref newRoot, ref newDecl, depth + 1);
            return;
        }
        ThrowHelper.ThrowInvalidOperationException("Unsupported document-level XML node.");
    }

    private XmlElementNode RequireRoot() =>
        _root ?? throw new InvalidOperationException("The XML document does not contain a root element.");

    private void AddSingleItem(object? item, ref int insertIndex, int depth)
    {
        if (item is null)
            return;

        if (item is XmlDeclarationNode decl)
        {
            Declaration = decl;
            return;
        }

        if (item is XmlElementNode elem)
        {
            if (_root is not null)
                ThrowHelper.ThrowInvalidOperationException("An XML document cannot contain multiple root elements.");
            XmlElementNode toAttach = elem.Parent is not null || elem._document is not null ? elem.Clone() : elem;
            toAttach._document = this;
            _root = toAttach;
            InsertNodeTracking(toAttach, ref insertIndex);
            return;
        }

        if (item is XmlCommentNode or XmlProcessingInstructionNode)
        {
            InsertNodeTracking((XmlNode)item, ref insertIndex);
            return;
        }

        if (item is XmlElementView elemView)
        {
            if (_root is not null)
                ThrowHelper.ThrowInvalidOperationException("An XML document cannot contain multiple root elements.");
            XmlElementNode converted = elemView.ToElementNode();
            converted._document = this;
            _root = converted;
            InsertNodeTracking(converted, ref insertIndex);
            return;
        }

        if (item is XmlNodeView nodeView)
        {
            if (nodeView.Kind == XmlDomNodeKind.Element)
            {
                AddSingleItem(nodeView.AsElement(), ref insertIndex, depth);
                return;
            }
            if (nodeView.Kind is XmlDomNodeKind.Comment or XmlDomNodeKind.ProcessingInstruction)
            {
                InsertNodeTracking(XmlElementNode.ConvertNodeView(nodeView), ref insertIndex);
                return;
            }
            ThrowHelper.ThrowInvalidOperationException("Only elements, comments, and processing instructions are permitted at document root level.");
            return;
        }

        if (item is string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return;
            ThrowHelper.ThrowInvalidOperationException("Non-whitespace text is not permitted at document root level.");
            return;
        }

        if (item is IEnumerable enumerable)
        {
            if (depth >= MaxContentNestingDepth)
                ThrowHelper.ThrowInvalidOperationException("Functional content enumeration exceeds the maximum nesting depth.");
            foreach (object? child in enumerable)
                AddSingleItem(child, ref insertIndex, depth + 1);
            return;
        }

        ThrowHelper.ThrowInvalidOperationException("Unsupported document-level XML node.");
    }

    private void InsertNodeTracking(XmlNode node, ref int insertIndex)
    {
        if (insertIndex < 0)
        {
            _nodes.Add(node);
        }
        else
        {
            _nodes.Insert(insertIndex, node);
            insertIndex++;
        }
    }

    private static XmlDocumentNode ParseFromReader(CoreXmlReader reader, XmlSerializerOptions options)
    {
        var doc = new XmlDocumentNode();
        long? budget = options.MaxCharactersInDocument;

        while (reader.Read())
        {
            XmlSerializer.ThrowIfReaderFailed(reader);
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.XmlDeclaration:
                    doc.Declaration = ParseXmlDeclaration(reader.Value);
                    break;
                case CoreXmlNodeType.DocumentType:
                case CoreXmlNodeType.Whitespace:
                    break;
                case CoreXmlNodeType.Comment:
                    doc._nodes.Add(new XmlCommentNode(reader.Value, trusted: true));
                    break;
                case CoreXmlNodeType.ProcessingInstruction:
                    doc._nodes.Add(new XmlProcessingInstructionNode(reader.Name, reader.Value, trusted: true));
                    break;
                case CoreXmlNodeType.Element:
                {
                    if (doc._root is not null)
                        ThrowHelper.ThrowXmlProcessingException("Unexpected multiple root elements in XML document.");
                    XmlElementNode root = XmlElementNodeConverter.ReadSnapshot(reader, options, ref budget);
                    root._document = doc;
                    doc._root = root;
                    doc._nodes.Add(root);

                    // ReadSnapshot already positioned on the next token past the root EndElement.
                    while (!reader.EOF)
                    {
                        XmlSerializer.ThrowIfReaderFailed(reader);
                        switch (reader.NodeType)
                        {
                            case CoreXmlNodeType.None:
                            case CoreXmlNodeType.Whitespace:
                                break;
                            case CoreXmlNodeType.Comment:
                                doc._nodes.Add(new XmlCommentNode(reader.Value, trusted: true));
                                break;
                            case CoreXmlNodeType.ProcessingInstruction:
                                doc._nodes.Add(new XmlProcessingInstructionNode(reader.Name, reader.Value, trusted: true));
                                break;
                            default:
                                ThrowHelper.ThrowXmlProcessingException("Unexpected content after the root element.");
                                break;
                        }
                        if (!reader.Read()) break;
                    }
                    XmlSerializer.ThrowIfReaderFailed(reader);
                    return doc;
                }
                default:
                    ThrowHelper.ThrowXmlProcessingException("Expected an XML root element.");
                    break;
            }
        }

        XmlSerializer.ThrowIfReaderFailed(reader);
        ThrowHelper.ThrowXmlProcessingException("Expected an XML root element.");
        return null!;
    }

    private static XmlDeclarationNode ParseXmlDeclaration(string raw)
    {
        string version = ExtractPseudoAttribute(raw, "version") ?? "1.0";
        string? encoding = ExtractPseudoAttribute(raw, "encoding");
        string? standalone = ExtractPseudoAttribute(raw, "standalone");
        return new XmlDeclarationNode(version, encoding, standalone);
    }

    private static string? ExtractPseudoAttribute(string raw, string name)
    {
        ReadOnlySpan<char> span = raw.AsSpan();
        int i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && char.IsWhiteSpace(span[i]))
                i++;
            int nameStart = i;
            while (i < span.Length && span[i] != '=' && !char.IsWhiteSpace(span[i]))
                i++;
            ReadOnlySpan<char> key = span.Slice(nameStart, i - nameStart);
            while (i < span.Length && char.IsWhiteSpace(span[i]))
                i++;
            if (i >= span.Length || span[i] != '=')
                break;
            i++;
            while (i < span.Length && char.IsWhiteSpace(span[i]))
                i++;
            if (i >= span.Length || span[i] is not ('"' or '\''))
                break;
            char quote = span[i++];
            int valStart = i;
            while (i < span.Length && span[i] != quote)
                i++;
            if (i >= span.Length)
                break;
            ReadOnlySpan<char> val = span.Slice(valStart, i - valStart);
            i++;
            if (key.SequenceEqual(name.AsSpan()))
                return val.ToString();
        }
        return null;
    }
}
