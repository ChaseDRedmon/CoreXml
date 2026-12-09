// Fragment traversal and lexical compatibility adapted from .NET runtime v10.0.8
// XmlReader.cs, XmlReaderAsync.cs, XmlWriter.cs, XmlTextWriter.cs and XmlTextEncoder.cs.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See DOTNET-LICENSE.txt in this directory.

using System.Text.Xml.Internal;

namespace System.Text.Xml;

// Event reconstruction, not source markup. Utf8XmlWriter deliberately has different
// CR/tab, quote, empty-tag and PI rules, so it cannot render these legacy fragments.
internal static class CoreXmlFragmentRenderer
{
    internal static string Read(CoreXmlReader reader, bool outer)
    {
        if (reader.ReadState != CoreXmlReadState.Interactive) return string.Empty;
        if (reader.NodeType == CoreXmlNodeType.Attribute)
            return new Renderer(reader, outer).Attribute();
        if (reader.NodeType != CoreXmlNodeType.Element)
        {
            reader.Read();
            return string.Empty;
        }

        var renderer = new Renderer(reader, outer);
        int depth = reader.Depth;
        if (outer)
        {
            do { renderer.Node(); }
            while (reader.Read() && (depth < reader.Depth ||
                depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement));
        }
        else
        {
            while (reader.Read() && depth < reader.Depth) renderer.Node();
            if (depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement) reader.Read();
        }
        return renderer.Output.ToString();
    }

    internal static async Task<string> ReadAsync(CoreXmlReader reader, bool outer)
    {
        if (reader.ReadState != CoreXmlReadState.Interactive) return string.Empty;
        if (reader.NodeType == CoreXmlNodeType.Attribute)
            return new Renderer(reader, outer).Attribute();
        if (reader.NodeType != CoreXmlNodeType.Element)
        {
            await reader.ReadAsync().ConfigureAwait(false);
            return string.Empty;
        }

        var renderer = new Renderer(reader, outer);
        int depth = reader.Depth;
        if (outer)
        {
            do { renderer.Node(); }
            while (await reader.ReadAsync().ConfigureAwait(false) && (depth < reader.Depth ||
                depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement));
        }
        else
        {
            while (await reader.ReadAsync().ConfigureAwait(false) && depth < reader.Depth) renderer.Node();
            if (depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement)
                await reader.ReadAsync().ConfigureAwait(false);
        }
        return renderer.Output.ToString();
    }

    private sealed class Renderer(CoreXmlReader reader, bool outer)
    {
        private readonly bool _fourthEdition = reader.Settings?.XmlEdition == Xml10Edition.Fourth;
        internal readonly StringBuilder Output = new();
        // Only emitted bindings belong here, not the reader's inherited context.
        // Local undo markers avoid copying the namespace map for every element.
        private readonly List<(string Prefix, string Uri)> _bindings = [("", "")];
        private readonly Stack<(string Name, int First)> _elements = new();
        private char _quote = '"';

        internal string Attribute()
        {
            string name = QName(reader.Prefix, reader.LocalName);
            if (outer) Output.Append(name).Append("=\"");
            else _quote = reader.QuoteChar;
            AttributeValue(attribute: outer);
            if (outer) Output.Append('"');
            return Output.ToString();
        }

        private void AttributeValue(bool attribute)
        {
            string name = reader.Name;
            while (reader.ReadAttributeValue())
            {
                if (reader.NodeType == CoreXmlNodeType.EntityReference) Entity();
                else Escape(reader.Value, attribute);
            }
            reader.MoveToAttribute(name);
        }

        internal void Node()
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    StartElement();
                    break;
                case CoreXmlNodeType.EndElement:
                    QName(reader.Prefix, reader.LocalName);
                    Output.Append("</").Append(_elements.Peek().Name).Append('>');
                    PopElement();
                    break;
                case CoreXmlNodeType.Text:
                    Escape(reader.Value, attribute: false);
                    break;
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    string whitespace = reader.Value;
                    foreach (char character in whitespace)
                        if (character is not (' ' or '\t' or '\r' or '\n'))
                        {
#pragma warning disable MA0015 // Reached via zero-parameter ReadInnerXml/ReadOuterXml; preserve ParamName == null.
                            throw new ArgumentException("XML whitespace is required.");
#pragma warning restore MA0015
                        }
                    Escape(whitespace, attribute: false);
                    break;
                case CoreXmlNodeType.CDATA:
                    Literal("<![CDATA[", "]]>", "]]>");
                    break;
                case CoreXmlNodeType.Comment:
                    string comment = reader.Value;
                    if (comment.EndsWith('-'))
                    {
#pragma warning disable MA0015 // Reached via zero-parameter ReadInnerXml/ReadOuterXml; preserve ParamName == null.
                        throw new ArgumentException("Invalid XML comment.");
#pragma warning restore MA0015
                    }
                    Literal("<!--", "-->", "--");
                    break;
                case CoreXmlNodeType.ProcessingInstruction:
                case CoreXmlNodeType.XmlDeclaration:
                    string target = QNameName(reader.Name);
                    Output.Append("<?").Append(target).Append(' ');
                    Literal("", "?>", "?>");
                    break;
                case CoreXmlNodeType.EntityReference:
                    Entity();
                    break;
                case CoreXmlNodeType.DocumentType:
                    // A DOCTYPE is not an ordinary element/attribute descendant.
                    // Never accept arbitrary internal-subset markup as raw output.
                    throw new NotSupportedException("Document types cannot occur in an element fragment.");
            }
        }

        private void StartElement()
        {
            string prefix = reader.Prefix;
            string name = QName(prefix, reader.LocalName);
            string uri = reader.NamespaceURI;
            bool empty = reader.IsEmptyElement;
            int first = _bindings.Count;
            _elements.Push((name, first));
            var pending = new List<string>();
            RequireBinding(prefix, uri, pending);
            Output.Append('<').Append(name);
            if (!outer) _quote = reader.QuoteChar;
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.IsDefault) continue;
                    string attributePrefix = reader.Prefix;
                    string local = reader.LocalName;
                    string attributeUri = reader.NamespaceURI;
                    string attributeName = QName(attributePrefix, local);
                    bool declaration = string.Equals(attributePrefix, "xmlns", StringComparison.Ordinal) || attributePrefix.Length == 0 && string.Equals(local, "xmlns", StringComparison.Ordinal);
                    if (declaration)
                    {
                        string declaredPrefix = attributePrefix.Length == 0 ? "" : local;
                        string declaredUri = reader.Value;
                        ValidateBinding(declaredPrefix, declaredUri);
                        Bind(declaredPrefix, declaredUri);
                        pending.Remove(declaredPrefix);
                    }
                    else if (attributeUri.Length != 0 && !string.Equals(attributePrefix, "xml", StringComparison.Ordinal))
                    {
                        // XmlTextWriter reuses the newest named binding when the
                        // requested prefix was already declared in this start tag.
                        if (LocalBinding(attributePrefix, first))
                            attributePrefix = FindPrefix(attributeUri) ?? attributePrefix;
                        RequireBinding(attributePrefix, attributeUri, pending);
                        attributeName = QName(attributePrefix, local);
                    }
                    Output.Append(' ').Append(attributeName).Append('=').Append(_quote);
                    AttributeValue(attribute: true);
                    Output.Append(_quote);
                } while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            // Native named declarations are newest-first; default is always last.
            for (int i = pending.Count - 1; i >= 0; i--)
                if (pending[i].Length != 0) Declaration(pending[i]);
            if (pending.Contains("")) Declaration("");
            Output.Append(empty ? " />" : ">");
            if (empty) PopElement();
        }

        private void PopElement()
        {
            int first = _elements.Pop().First;
            _bindings.RemoveRange(first, _bindings.Count - first);
        }

        private string? Lookup(string prefix)
        {
            for (int i = _bindings.Count - 1; i >= 0; i--)
                if (string.Equals(_bindings[i].Prefix, prefix, StringComparison.Ordinal)) return _bindings[i].Uri;
            return null;
        }

        private bool LocalBinding(string prefix, int first)
        {
            for (int i = _bindings.Count - 1; i >= first; i--)
                if (string.Equals(_bindings[i].Prefix, prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        private string? FindPrefix(string uri)
        {
            for (int i = _bindings.Count - 1; i >= 0; i--)
                if (_bindings[i].Prefix.Length != 0 && string.Equals(_bindings[i].Uri, uri, StringComparison.Ordinal) &&
                    string.Equals(Lookup(_bindings[i].Prefix), uri, StringComparison.Ordinal)) return _bindings[i].Prefix;
            return null;
        }

        private void Bind(string prefix, string uri)
        {
            if (!string.Equals(Lookup(prefix), uri, StringComparison.Ordinal)) _bindings.Add((prefix, uri));
        }

        private void RequireBinding(string prefix, string uri, List<string> pending)
        {
            ValidateBinding(prefix, uri);
            if (string.Equals(Lookup(prefix), uri, StringComparison.Ordinal)) return;
            Bind(prefix, uri);
            pending.Add(prefix);
        }

        private static void ValidateBinding(string prefix, string uri)
        {
            if (Utf8XmlNamespaceScope.InvalidBinding(prefix, uri))
            {
#pragma warning disable MA0015 // Reached via zero-parameter ReadInnerXml/ReadOuterXml; preserve ParamName == null.
                throw new ArgumentException("Invalid namespace binding.");
#pragma warning restore MA0015
            }
            Utf8XmlWriter.ValidateCharacters(uri);
        }

        private void Declaration(string prefix)
        {
            Output.Append(" xmlns");
            if (prefix.Length != 0) Output.Append(':').Append(prefix);
            Output.Append('=').Append(_quote);
            Escape(Lookup(prefix)!, attribute: true);
            Output.Append(_quote);
        }

        private string QName(string prefix, string local)
        {
            if (!XmlNameCharacters.IsNCName(local, _fourthEdition) ||
                prefix.Length != 0 && !XmlNameCharacters.IsNCName(prefix, _fourthEdition))
            {
#pragma warning disable MA0015 // Reached via zero-parameter ReadInnerXml/ReadOuterXml; preserve ParamName == null.
                throw new ArgumentException("An XML qualified name is required.");
#pragma warning restore MA0015
            }
            return prefix.Length == 0 ? local : prefix + ":" + local;
        }

        private string QNameName(string name)
        {
            int colon = name.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? QName("", name) : QName(name[..colon], name[(colon + 1)..]);
        }

        private void Entity()
        {
            Output.Append('&').Append(QNameName(reader.Name)).Append(';');
        }

        private void Literal(string start, string end, string forbidden)
        {
            string value = reader.Value;
            Utf8XmlWriter.ValidateCharacters(value);
            if (value.Contains(forbidden, StringComparison.Ordinal))
            {
#pragma warning disable MA0015 // Reached via zero-parameter ReadInnerXml/ReadOuterXml; preserve ParamName == null.
                throw new ArgumentException("Invalid XML delimited content.");
#pragma warning restore MA0015
            }
            Output.Append(start).Append(value).Append(end);
        }

        private void Escape(string value, bool attribute)
        {
            Utf8XmlWriter.ValidateCharacters(value);
            int start = 0;
            for (int i = 0; i < value.Length; i++)
            {
                string? escaped = value[i] switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '"' when attribute && _quote == '"' => "&quot;",
                    '\'' when attribute && _quote == '\'' => "&apos;",
                    '\r' when attribute => "&#xD;",
                    '\n' when attribute => "&#xA;",
                    _ => null
                };
                if (escaped is null) continue;
                Output.Append(value, start, i - start).Append(escaped);
                start = i + 1;
            }
            Output.Append(value, start, value.Length - start);
        }
    }
}
