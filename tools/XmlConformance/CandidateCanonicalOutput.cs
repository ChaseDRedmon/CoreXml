using System.Text;
using System.Xml;
using System.Text.Xml.Experimental.Reader;
using System.Text.Xml.Experimental.Tokens;
using Token = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader.Token;
using TokenKind = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader.TokenKind;

namespace XmlConformance;

/// <summary>Finite DTD-free xmltest second canonical form, not W3C C14N.</summary>
internal static class CandidateCanonicalOutput
{
    // Keep the candidate's finite grammar, depth, attribute, token and character quotas.
    private const int MaxInputBytes = 64 * 1024 * 1024;
    private const int ChunkBytes = 4096;

    public static byte[] Render(ReadOnlyMemory<byte> input, int maxOutputBytes, bool dtdAware = false)
    {
        if (maxOutputBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxOutputBytes));
        if (input.Length > MaxInputBytes) throw new CanonicalResourceLimitException("Canonical input byte limit.");

        var reader = new CandidateUtf8XmlTokenReader(
            new CandidateUtf8XmlTokenReader.Limits(MaxDocumentBytes: MaxInputBytes),
            namespaceAware: true, lexicalMode: true);
        using var output = new MemoryStream();
        var attributes = new List<Token>();
        string? startName = null;

        // Never construct an escaped string, or grow the output buffer past its quota.
        void Write(ReadOnlySpan<char> value)
        {
            int count = Encoding.UTF8.GetByteCount(value);
            if (count > maxOutputBytes - output.Length)
                throw new CanonicalResourceLimitException("Canonical output byte limit.");
            int end = checked((int)output.Length + count);
            if (end > output.Capacity)
                output.Capacity = (int)Math.Min(maxOutputBytes,
                    Math.Max(end, Math.Max(256L, (long)output.Capacity * 2)));
            int offset = (int)output.Length;
            output.SetLength(end);
            Encoding.UTF8.GetBytes(value, output.GetBuffer().AsSpan(offset, count));
        }

        void Escaped(string value)
        {
            int start = 0;
            for (int i = 0; i < value.Length; i++)
            {
                string? replacement = value[i] switch
                {
                    '"' => "&quot;",
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '\t' => "&#9;",
                    '\n' => "&#10;",
                    '\r' => "&#13;",
                    _ => null
                };
                if (replacement == null) continue;
                Write(value.AsSpan(start, i - start));
                Write(replacement);
                start = i + 1;
            }
            Write(value.AsSpan(start));
        }

        void FinishStart()
        {
            if (startName == null) return;
            Write("<");
            Write(startName);
            // Namespace declarations participate as lexical attributes, not URI/local-name keys.
            attributes.Sort((a, b) => CompareNames(a.Name, b.Name));
            foreach (Token attribute in attributes)
            {
                Write(" ");
                Write(attribute.Name);
                Write("=\"");
                Escaped(attribute.Value);
                Write("\"");
            }
            Write(">");
            startName = null;
            attributes.Clear();
        }

        void Emit(Token token)
        {
            if (token.Kind is TokenKind.Attribute or TokenKind.NamespaceDeclaration)
            {
                if (startName == null) throw new InvalidDataException("Attribute without a start tag.");
                attributes.Add(token);
                return;
            }
            FinishStart();
            switch (token.Kind)
            {
                case TokenKind.StartElement:
                    startName = token.Name;
                    break;
                case TokenKind.EndElement:
                    Write("</");
                    Write(token.Name);
                    Write(">");
                    break;
                case TokenKind.Text:
                case TokenKind.CData:
                    Escaped(token.Value);
                    break;
                case TokenKind.ProcessingInstruction:
                    Write("<?");
                    Write(token.Name);
                    // xmltest requires this separator even when the PI data is empty.
                    Write(" ");
                    Write(token.Value);
                    Write("?>");
                    break;
                case TokenKind.Comment:
                case TokenKind.XmlDeclaration:
                    break;
                default:
                    throw new NotSupportedException("Unsupported canonical token.");
            }
        }

        if (dtdAware)
        {
            foreach (Token token in DecodedTokens(input)) Emit(token);
        }
        else
        {
        int position = 0;
        do
        {
            int length = Math.Min(ChunkBytes, input.Length - position);
            bool final = position + length == input.Length;
            Token[] tokens = reader.Feed(input.Span.Slice(position, length), final, out int consumed);
            if (consumed != length) throw new InvalidDataException("Incomplete candidate consumption.");
            foreach (Token token in tokens) Emit(token);
            position += length;
            if (final) break;
        } while (true);
        }
        FinishStart();
        // Earlier events are provisional: only successful final EOF exposes any bytes.
        return output.ToArray();
    }

    // The decoded reader expands internal entities and supplies normalized/default attributes.
    // Reject incomplete information before reading Value, which can flatten unresolved segments.
    private static IEnumerable<Token> DecodedTokens(ReadOnlyMemory<byte> input)
    {
        using var source = new MemoryStream(input.ToArray(), writable: false);
        using var reader = new CandidateXmlReader(source, allowDtd: true,
            documentLimit: 16 * 1024 * 1024, entityLimit: 1024 * 1024,
            elementDepthLimit: 64, entityDepthLimit: 64, contentModelDepthLimit: 64);
        void RequireResolved()
        {
            if (reader.UnresolvedReference is { } reference)
                throw new NotSupportedException($"Unresolved entity '{reference.Name}' in {reference.Context} at {reference.Location}; canonical output requires complete replacement text.");
            if (reader.NodeType == XmlNodeType.EntityReference)
                throw new NotSupportedException($"Unresolved entity '{reader.Name}'; canonical output requires complete replacement text.");
        }
        while (reader.Read())
        {
            RequireResolved();
            switch (reader.NodeType)
            {
                case XmlNodeType.DocumentType:
                    if (reader.Dtd!.Notations.Count != 0)
                        throw new NotSupportedException("Second Canonical Form notation output requires identifier URI normalization; notation-bearing documents are unsupported.");
                    if (reader.Dtd.HasParameterEntityReferences)
                        throw new NotSupportedException("Parameter entity references may leave declarations/default attributes incomplete; canonical DTD profile unsupported.");
                    break;
                case XmlNodeType.Element:
                    string name = reader.Name;
                    bool empty = reader.IsEmptyElement;
                    yield return new Token(TokenKind.StartElement, name, "");
                    for (int i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        string attributeName = reader.Name;
                        while (reader.ReadAttributeValue()) RequireResolved();
                        reader.MoveToAttribute(i);
                        yield return new Token(TokenKind.Attribute, attributeName, reader.Value);
                    }
                    reader.MoveToElement();
                    if (empty) yield return new Token(TokenKind.EndElement, name, "");
                    break;
                case XmlNodeType.EndElement:
                    yield return new Token(TokenKind.EndElement, reader.Name, "");
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    if (reader.Depth > 0) yield return new Token(TokenKind.Text, "", reader.Value);
                    break;
                case XmlNodeType.ProcessingInstruction:
                    yield return new Token(TokenKind.ProcessingInstruction, reader.Name, reader.Value);
                    break;
                case XmlNodeType.XmlDeclaration:
                    if (reader.GetAttribute("version") != "1.0")
                        throw new NotSupportedException("Decoded canonical output requires XML version 1.0.");
                    break;
                case XmlNodeType.Comment:
                    break;
                default:
                    throw new NotSupportedException($"Unsupported decoded canonical node {reader.NodeType}.");
            }
        }
    }

    private static int CompareNames(string left, string right)
    {
        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            int order = a.Current.Value.CompareTo(b.Current.Value);
            if (order != 0) return order;
        }
        return b.MoveNext() ? -1 : 0;
    }
}
