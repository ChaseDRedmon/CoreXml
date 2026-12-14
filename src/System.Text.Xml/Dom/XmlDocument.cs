using System.Buffers;

namespace System.Text.Xml.Dom;

/// <summary>Owns one read-only UTF-8 document. Dispose it after using all its element views.</summary>
/// <remarks>Only the root subtree is exposed. Concurrent disposal and navigation are not supported.</remarks>
public sealed class XmlDocument : IDisposable
{
    // Flat preorder index: Next skips one complete subtree. Text points into
    // the owned bytes. Names and attribute values serve namespace checks too.
    private readonly record struct Token(XmlTokenType Kind, int Offset = 0, int Length = 0,
        string Name = "", string Namespace = "", string Value = "", int Parent = -1,
        int Next = 0, bool Escaped = false);

    private byte[]? _data;
    private Token[]? _tokens;
    private int _count;

    private XmlDocument() { }

    /// <summary>Parses one complete UTF-8 XML document. The input can be reused on return.</summary>
    /// <remarks>
    /// The byte limit includes prolog and trailing content. Reader options govern the XML edition,
    /// structure limits and skipped events. Namespace names are always checked. No DTD resolution.
    /// </remarks>
    public static XmlDocument Parse(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = 16 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        if (utf8Xml.Length > maxDocumentBytes)
            ThrowHelper.ThrowInvalidOperationException("The XML document exceeds the byte limit.");

        var document = new XmlDocument();
        try
        {
            document._data = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            utf8Xml.CopyTo(document._data);
            document._tokens = ArrayPool<Token>.Shared.Rent(16);
            document.Index(document._data.AsSpan(0, utf8Xml.Length), options);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>Gets the document element, excluding the prolog and epilog.</summary>
    public XmlElementView RootElement
    {
        get
        {
            ObjectDisposedException.ThrowIf(_tokens is null, this);
            return new XmlElementView(this, 0);
        }
    }

    /// <summary>Invalidates all views and returns the cleared buffers to their pools.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _tokens, null) is { } tokens)
            ArrayPool<Token>.Shared.Return(tokens, clearArray: true);
        if (Interlocked.Exchange(ref _data, null) is { } data)
            ArrayPool<byte>.Shared.Return(data, clearArray: true);
    }

    private Token At(int index)
    {
        ObjectDisposedException.ThrowIf(_tokens is null, this);
        return _tokens[index];
    }

    private void Add(Token token)
    {
        if (_count == _tokens!.Length)
        {
            Token[] next = ArrayPool<Token>.Shared.Rent(checked(_count * 2));
            _tokens.CopyTo(next, 0);
            ArrayPool<Token>.Shared.Return(_tokens, clearArray: true);
            _tokens = next;
        }
        _tokens[_count++] = token;
    }

    private static int Offset(ReadOnlySpan<byte> source, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty) return 0;
        if (!source.Overlaps(value, out int offset) || offset < 0 || offset > source.Length - value.Length)
            ThrowHelper.ThrowInvalidOperationException("Expected a contiguous XML token.");
        return offset;
    }

    private void Index(ReadOnlySpan<byte> data, Utf8XmlReaderOptions options)
    {
        var reader = new Utf8XmlReader(data, state: new Utf8XmlReaderState(options));
        var scope = new Utf8XmlNamespaceScope(options.Edition == Xml10Edition.Fourth);
        var attributes = new List<KeyValuePair<string, string>>();
        int parent = -1;
        bool more = reader.Read();
        while (more)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int start = Offset(data, reader.NameSpan) - 1;
                string name = reader.GetName();
                attributes.Clear();
                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    attributes.Add(new(reader.GetName(), reader.GetString()));

                // A later declaration in the same tag also binds earlier names.
                scope.Push(name, attributes);
                int element = _count;
                Add(new Token(XmlTokenType.StartElement, start, Name: name,
                    Namespace: scope.ElementNamespace, Parent: parent));
                parent = element;
                foreach ((string key, string value) in attributes)
                    Add(new Token(XmlTokenType.Attribute, Name: key,
                        Namespace: scope.AttributeNamespaceValidated(key), Value: value));
                continue; // Process the first non-attribute token, including a synthetic end.
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                Token open = At(parent);
                Add(new Token(XmlTokenType.EndElement));
                _tokens![parent] = open with { Length = checked((int)reader.BytesConsumed) - open.Offset, Next = _count };
                parent = open.Parent;
                scope.Pop();
            }
            else if (parent >= 0)
            {
                Add(new Token(reader.TokenType, Offset(data, reader.ValueSpan), reader.ValueSpan.Length,
                    Name: reader.TokenType == XmlTokenType.ProcessingInstruction ? reader.GetName() : "",
                    Escaped: reader.ValueIsEscaped));
            }
            more = reader.Read();
        }
        if (_count == 0 || parent != -1) ThrowHelper.ThrowFormatException("Expected a complete document element.");
    }

    internal string Name(int index) => At(index).Name;
    internal string NamespaceUri(int index) => At(index).Namespace;
    internal int RawLength(int index) => At(index).Length;

    internal bool TryCopy(int index, Span<byte> destination, out int bytesWritten)
    {
        Token element = At(index);
        bool copied = _data.AsSpan(element.Offset, element.Length).TryCopyTo(destination);
        bytesWritten = copied ? element.Length : 0;
        return copied;
    }

    internal string? Attribute(int index, string localName, string namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        for (int i = index + 1; ; i++)
        {
            Token attribute = At(i);
            if (attribute.Kind != XmlTokenType.Attribute) return null;
            int start = attribute.Name.IndexOf(':', StringComparison.Ordinal) + 1;
            if (string.Equals(attribute.Namespace, namespaceUri, StringComparison.Ordinal)
                && attribute.Name.AsSpan(start).SequenceEqual(localName))
                return attribute.Value;
        }
    }

    internal IEnumerable<XmlElementView> Elements(int index)
    {
        int end = At(index).Next - 1;
        for (int i = index + 1; i < end;)
        {
            Token token = At(i);
            if (token.Kind == XmlTokenType.StartElement)
            {
                yield return new XmlElementView(this, i);
                i = token.Next;
            }
            else
            {
                i++;
            }
        }
    }

    private string Decode(Token token)
    {
        ReadOnlySpan<byte> raw = _data.AsSpan(token.Offset, token.Length);
        if (!token.Escaped) return Encoding.UTF8.GetString(raw);
        byte[]? rented = null;
        Span<byte> decoded = raw.Length <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            int length = Utf8XmlReader.UnescapeToUtf8(raw, token.Kind, decoded);
            return Encoding.UTF8.GetString(decoded[..length]);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    internal string InnerText(int index)
    {
        string? first = null;
        StringBuilder? result = null;
        int end = At(index).Next - 1;
        for (int i = index + 1; i < end; i++)
        {
            Token token = At(i);
            if (token.Kind is not (XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)) continue;
            if (first is null) first = Decode(token);
            else (result ??= new StringBuilder(first)).Append(Decode(token));
        }
        return result?.ToString() ?? first ?? string.Empty;
    }

    // Carry even bindings used only in QName-valued content. The closest
    // declaration wins. Explicit declarations on the selected element are
    // replayed in the ordinary attribute loop, never emitted twice.
    private void WriteInheritedBindings(Utf8XmlWriter writer, int index)
    {
        HashSet<string>? seen = null;
        for (int ancestor = index; ancestor >= 0; ancestor = At(ancestor).Parent)
        {
            for (int i = ancestor + 1; ; i++)
            {
                Token token = At(i);
                if (token.Kind != XmlTokenType.Attribute) break;
                if (!Utf8XmlNamespaceScope.IsDeclaration(token.Name)) continue;
                if ((seen ??= new(StringComparer.Ordinal)).Add(token.Name) && ancestor != index)
                    writer.Attribute(token.Name, token.Value);
            }
        }
        if (seen?.Contains("xmlns") != true && writer.InheritsDefaultNamespace)
            writer.Attribute("xmlns", "");
    }

    internal void WriteTo(int index, Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        int end = At(index).Next;
        for (int i = index; i < end; i++)
        {
            Token token = At(i);
            switch (token.Kind)
            {
                case XmlTokenType.StartElement:
                    writer.StartElement(token.Name);
                    if (i == index) WriteInheritedBindings(writer, index);
                    break;
                case XmlTokenType.Attribute:
                    writer.Attribute(token.Name, token.Value);
                    break;
                case XmlTokenType.EndElement:
                    writer.EndElement();
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.Whitespace:
                    writer.Text(Decode(token));
                    break;
                case XmlTokenType.CData:
                    writer.CData(Decode(token));
                    break;
                case XmlTokenType.Comment:
                    writer.Comment(Decode(token));
                    break;
                case XmlTokenType.ProcessingInstruction:
                    writer.ProcessingInstruction(token.Name, Decode(token));
                    break;
            }
        }
    }
}
