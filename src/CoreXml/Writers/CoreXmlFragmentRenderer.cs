// Fragment traversal and lexical compatibility adapted from .NET runtime v10.0.8
// XmlReader.cs, XmlReaderAsync.cs, XmlWriter.cs, XmlTextWriter.cs and XmlTextEncoder.cs.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See DOTNET-LICENSE.txt in this directory.

using CoreXml.Internal;
using System.Text;

namespace CoreXml;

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

    internal static async Task<string> ReadAsync(CoreXmlReader reader, bool outer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (reader.ReadState != CoreXmlReadState.Interactive) return string.Empty;
        if (reader.NodeType == CoreXmlNodeType.Attribute)
            return new Renderer(reader, outer).Attribute();
        if (reader.NodeType != CoreXmlNodeType.Element)
        {
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return string.Empty;
        }

        var renderer = new Renderer(reader, outer);
        int depth = reader.Depth;
        if (outer)
        {
            do { renderer.Node(); }
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && (depth < reader.Depth ||
                depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement));
        }
        else
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && depth < reader.Depth) renderer.Node();
            if (depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement)
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        return renderer.Output.ToString();
    }

    private sealed class Renderer(CoreXmlReader reader, bool outer)
    {
        private readonly bool _fourthEdition = reader.Settings?.XmlEdition == Xml10Edition.Fourth;
        private readonly bool _xml11 = reader.Settings?.XmlVersion == XmlVersion.Xml11;
        internal readonly StringBuilder Output = new();
        // Only emitted bindings belong here, not the reader's inherited context.
        // Local undo markers avoid copying the namespace map for every element.
        private readonly List<(string Prefix, string Uri)> _bindings = [("", "")];
        private readonly Stack<(string Name, int First)> _elements = new();
        private char _quote = '"';

        internal string Attribute()
        {
            string name = QName(reader.Prefix, reader.LocalName);
            char quote = ValidateQuoteChar(reader.QuoteChar);
            if (outer) Output.Append(name).Append("=\"");
            else _quote = quote;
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
                else Escape(reader.Value ?? string.Empty, attribute);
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
                    Escape(reader.Value ?? string.Empty, attribute: false);
                    break;
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    string whitespace = reader.Value ?? string.Empty;
                    if (XmlCharacterScan.IndexOfNonSpace(whitespace) >= 0)
                        ThrowHelper.ThrowArgumentException("XML whitespace is required.");
                    Escape(whitespace, attribute: false);
                    break;
                case CoreXmlNodeType.CDATA:
                    Literal(reader.Value ?? string.Empty, "<![CDATA[", "]]>", "]]>");
                    break;
                case CoreXmlNodeType.Comment:
                {
                    string comment = reader.Value ?? string.Empty;
                    if (comment.Length > 0 && comment[^1] == '-')
                    {
                        ThrowHelper.ThrowArgumentException("Invalid XML comment.");
                    }
                    Literal(comment, "<!--", "-->", "--");
                    break;
                }
                case CoreXmlNodeType.ProcessingInstruction:
                {
                    string target = ValidateProcessingInstructionTarget(reader.Name);
                    string data = reader.Value ?? string.Empty;
                    Output.Append("<?").Append(target).Append(' ');
                    Literal(data, "", "?>", "?>");
                    break;
                }
                case CoreXmlNodeType.XmlDeclaration:
                    ThrowHelper.ThrowArgumentException("An XML declaration cannot occur in an element fragment.");
                    break;
                case CoreXmlNodeType.EntityReference:
                    Entity();
                    break;
                case CoreXmlNodeType.DocumentType:
                    // A DOCTYPE is not an ordinary element/attribute descendant.
                    // Never accept arbitrary internal-subset markup as raw output.
                    ThrowHelper.ThrowNotSupportedException("Document types cannot occur in an element fragment.");
                    break;
            }
        }

        private void StartElement()
        {
            string prefix = reader.Prefix ?? string.Empty;
            string name = QName(prefix, reader.LocalName);
            string uri = reader.NamespaceURI ?? string.Empty;
            bool empty = reader.IsEmptyElement;
            int first = _bindings.Count;
            _elements.Push((name, first));
            var pending = new List<string>();
            RequireBinding(prefix, uri, pending);
            Output.Append('<').Append(name);
            char elemQuote = ValidateQuoteChar(reader.QuoteChar);
            if (!outer) _quote = elemQuote;
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.IsDefault) continue;
                    _ = ValidateQuoteChar(reader.QuoteChar);
                    string attributePrefix = reader.Prefix ?? string.Empty;
                    string local = reader.LocalName ?? string.Empty;
                    string attributeUri = reader.NamespaceURI ?? string.Empty;
                    string attributeName = QName(attributePrefix, local);
                    bool declaration = string.Equals(attributePrefix, "xmlns", StringComparison.Ordinal) || attributePrefix.Length == 0 && string.Equals(local, "xmlns", StringComparison.Ordinal);
                    if (declaration)
                    {
                        string declaredPrefix = attributePrefix.Length == 0 ? "" : local;
                        string declaredUri = reader.Value ?? string.Empty;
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

        private void ValidateBinding(string prefix, string uri)
        {
            if (Utf8XmlNamespaceScope.InvalidBinding(prefix, uri, _xml11))
            {
                ThrowHelper.ThrowArgumentException("Invalid namespace binding.");
            }
            if (_xml11) Utf8XmlWriter.ValidateXml11Characters(uri);
            else Utf8XmlWriter.ValidateCharacters(uri);
        }

        private void Declaration(string prefix)
        {
            Output.Append(" xmlns");
            if (prefix.Length != 0) Output.Append(':').Append(prefix);
            Output.Append('=').Append(_quote);
            Escape(Lookup(prefix)!, attribute: true);
            Output.Append(_quote);
        }

        private static char ValidateQuoteChar(char quote)
        {
            if (quote is not ('"' or '\''))
            {
                ThrowHelper.ThrowArgumentException("An XML attribute quote character is required.");
            }
            return quote;
        }

        private string ValidateProcessingInstructionTarget(string? target)
        {
            if (string.IsNullOrEmpty(target) ||
                !XmlNameCharacters.IsNCName(target, _fourthEdition) ||
                Ascii.EqualsIgnoreCase(target, "xml"))
            {
                ThrowHelper.ThrowArgumentException("Invalid XML processing instruction target.");
            }
            return target;
        }

        private string QName(string? prefix, string? local)
        {
            prefix ??= string.Empty;
            local ??= string.Empty;
            if (!XmlNameCharacters.IsNCName(local, _fourthEdition) ||
                prefix.Length != 0 && !XmlNameCharacters.IsNCName(prefix, _fourthEdition))
            {
                ThrowHelper.ThrowArgumentException("An XML qualified name is required.");
            }
            return prefix.Length == 0 ? local : prefix + ":" + local;
        }

        private string QNameName(string? name)
        {
            if (string.IsNullOrEmpty(name))
                return QName("", "");
            int colon = name.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? QName("", name) : QName(name[..colon], name[(colon + 1)..]);
        }

        private void Entity()
        {
            Output.Append('&').Append(QNameName(reader.Name)).Append(';');
        }

        private void Literal(string value, string start, string end, string forbidden)
        {
            if (_xml11) Utf8XmlWriter.ValidateXml11LiteralCharacters(value);
            else Utf8XmlWriter.ValidateCharacters(value);
            if (value.Contains(forbidden, StringComparison.Ordinal))
            {
                ThrowHelper.ThrowArgumentException("Invalid XML delimited content.");
            }
            Output.Append(start).Append(value).Append(end);
        }

        private void Escape(string value, bool attribute)
        {
            if (_xml11) Utf8XmlWriter.ValidateXml11Characters(value);
            else Utf8XmlWriter.ValidateCharacters(value);
            int start = 0, i = 0, nextSpecial = -1;
            while (i < value.Length)
            {
                int limit = value.Length;
                // If the previous group ended in an escape, consume another
                // short group before looking for a long run of plain text.
                if (!_xml11 && limit - i >= 32 && (i == 0 || i != start))
                {
                    // The writer also stops at CR in text, and TAB and " in
                    // attributes. Leave the legacy spelling to the switch.
                    // Remember the next writer special across single-quote hits.
                    // Otherwise an apostrophe-only value repeatedly scans its suffix.
                    if (nextSpecial < i)
                    {
                        int offset = XmlEscapeScan.IndexOf(value.AsSpan(i), attribute);
                        nextSpecial = offset < 0 ? limit : i + offset;
                    }
                    int next = nextSpecial;
                    if (attribute && _quote == '\'')
                    {
                        int single = value.AsSpan(i, next - i).IndexOf('\'');
                        if (single >= 0) next = i + single;
                    }
                    if (next == limit) break;
                    i = next;
                }
                limit = Math.Min(limit, i + 16);
                for (; i < limit; i++)
                {
                    char c = value[i];
                    string? escaped = c switch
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
                    if (escaped is not null)
                    {
                        if (i != start) Output.Append(value, start, i - start);
                        Output.Append(escaped);
                        start = i + 1;
                    }
                    else if (_xml11 && Utf8XmlWriter.NeedsXml11NumericEscape(c))
                    {
                        if (i != start) Output.Append(value, start, i - start);
                        Output.Append("&#x").Append(((int)c).ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                        start = i + 1;
                    }
                }
            }
            Output.Append(value, start, value.Length - start);
        }
    }
}
