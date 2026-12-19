using System.Globalization;

namespace System.Text.Xml.Trivia;

/// <summary>
/// Single-pass lossless UTF-8 lexical span scanner run after <see cref="Utf8XmlReader"/> has proven
/// well-formedness, UTF-8 validity, DTD absence, and security quotas.
/// </summary>
internal static class XmlTriviaScanner
{
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];
    private static ReadOnlySpan<byte> XmlDeclPrefix => "<?xml"u8;
    private static ReadOnlySpan<byte> CommentStart => "<!--"u8;
    private static ReadOnlySpan<byte> CommentEnd => "-->"u8;
    private static ReadOnlySpan<byte> CDataStart => "<![CDATA["u8;
    private static ReadOnlySpan<byte> CDataEnd => "]]>"u8;
    private static ReadOnlySpan<byte> PiEnd => "?>"u8;

    internal static void ValidateDocument(ReadOnlySpan<byte> utf8, XmlTriviaOptions options)
    {
        if (utf8.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Input length {utf8.Length} exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        var state = new Utf8XmlReaderState(options.ToReaderOptions(fragmentMode: false));
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, state);
        while (reader.Read())
        {
        }
    }

    internal static void ValidateFragment(ReadOnlySpan<byte> utf8, XmlTriviaOptions options, bool requireElement, int remainingDepth)
    {
        if (utf8.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Fragment length {utf8.Length} exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        if (remainingDepth <= 0)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Inserting fragment would exceed MaxDepth limit of {options.MaxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        }

        XmlTriviaOptions scopedOptions = options with { MaxDepth = remainingDepth };
        var state = new Utf8XmlReaderState(scopedOptions.ToReaderOptions(fragmentMode: true));
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, state);
        bool sawElement = false;
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                sawElement = true;
            }
        }

        if (requireElement && !sawElement)
        {
            throw new FormatException("Inserted XML fragment must contain at least one element.");
        }
    }

    internal static void ValidateAttributeName(ReadOnlySpan<byte> utf8Name, XmlTriviaOptions options)
    {
        if (utf8Name.IsEmpty)
        {
            throw new FormatException("Attribute name cannot be empty.");
        }

        if (utf8Name.Length > options.MaxNameLength)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Attribute name length {utf8Name.Length} exceeds MaxNameLength limit of {options.MaxNameLength}."),
                XmlProcessingFailureKind.MaxNameLengthExceeded);
        }

        // Synthesize `<e {name}=""/>` and validate with Utf8XmlReader so name rules match the document edition/version.
        int totalLen = 3 + utf8Name.Length + 5;
        Span<byte> buf = totalLen <= 128 ? stackalloc byte[totalLen] : new byte[totalLen];
        "<e "u8.CopyTo(buf);
        utf8Name.CopyTo(buf[3..]);
        "=\"\"/>"u8.CopyTo(buf[(3 + utf8Name.Length)..]);

        var state = new Utf8XmlReaderState(options.ToReaderOptions(fragmentMode: true));
        var reader = new Utf8XmlReader(buf, isFinalBlock: true, state);
        while (reader.Read())
        {
        }
    }

    internal static ScanResult Scan(XmlTriviaDocument owner, ReadOnlySpan<byte> bytes, bool xml11)
    {
        int pos = 0;
        bool hasBom = false;
        XmlTriviaSpan bomSpan = XmlTriviaSpan.Empty;

        if (bytes.StartsWith(Utf8Bom))
        {
            hasBom = true;
            bomSpan = new XmlTriviaSpan(0, 3);
            pos = 3;
        }

        XmlTriviaDeclaration? declaration = null;
        var prolog = new List<XmlTriviaNode>();
        var epilog = new List<XmlTriviaNode>();
        XmlTriviaElement? root = null;
        var stack = new Stack<XmlTriviaElement>();
        var rawAttributesScratch = new List<RawAttributeInfo>(8);

        // Optional XML declaration strictly immediately after optional BOM.
        // Per XML 1.1 §2.11 (matching Utf8XmlReader), XML declarations only allow ASCII XML whitespace.
        if (IsXmlDeclarationStart(bytes, pos))
        {
            declaration = ScanDeclaration(owner, bytes, ref pos);
            prolog.Add(declaration);
        }

        while (pos < bytes.Length)
        {
            if (bytes[pos] != (byte)'<')
            {
                int relNext = bytes[pos..].IndexOf((byte)'<');
                int end = relNext < 0 ? bytes.Length : pos + relNext;
                var span = new XmlTriviaSpan(pos, end - pos);
                pos = end;

                if (stack.Count == 0)
                {
                    var ws = new XmlTriviaWhitespace(owner, parent: null, span);
                    if (root is null)
                    {
                        prolog.Add(ws);
                    }
                    else
                    {
                        epilog.Add(ws);
                    }
                }
                else
                {
                    XmlTriviaElement current = stack.Peek();
                    if (IsAllWhitespace(span.Slice(bytes), xml11))
                    {
                        current.AddChild(new XmlTriviaWhitespace(owner, current, span));
                    }
                    else
                    {
                        current.AddChild(new XmlTriviaText(owner, current, span));
                    }
                }

                continue;
            }

            // Starts with '<'
            if (pos + 1 >= bytes.Length)
            {
                throw new FormatException("Unexpected end of input after '<'.");
            }

            byte next = bytes[pos + 1];
            if (next == (byte)'/')
            {
                XmlTriviaElement closed = stack.Pop();
                int closeStart = pos;
                pos += 2;
                int closeNameStart = pos;
                pos = SkipName(bytes, pos, xml11);
                var closeNameSpan = new XmlTriviaSpan(closeNameStart, pos - closeNameStart);
                pos = SkipWhitespace(bytes, pos, xml11);
                if (pos >= bytes.Length || bytes[pos] != (byte)'>')
                {
                    throw new FormatException("Expected '>' at end of closing tag.");
                }

                pos++;
                closed.ContentSpan = new XmlTriviaSpan(closed.OpenTagSpan.End, closeStart - closed.OpenTagSpan.End);
                closed.CloseTagSpan = new XmlTriviaSpan(closeStart, pos - closeStart);
                closed.CloseTagNameSpan = closeNameSpan;
                closed.FullSpan = new XmlTriviaSpan(closed.OpenTagSpan.Start, pos - closed.OpenTagSpan.Start);
            }
            else if (next == (byte)'!')
            {
                if (bytes[pos..].StartsWith(CommentStart))
                {
                    XmlTriviaComment comment = ScanComment(owner, stack.Count > 0 ? stack.Peek() : null, bytes, ref pos);
                    AddNode(comment, stack, root, prolog, epilog);
                }
                else if (bytes[pos..].StartsWith(CDataStart))
                {
                    XmlTriviaElement parent = stack.Peek();
                    XmlTriviaCData cdata = ScanCData(owner, parent, bytes, ref pos);
                    parent.AddChild(cdata);
                }
                else
                {
                    throw new FormatException("Unexpected '<!' markup construct.");
                }
            }
            else if (next == (byte)'?')
            {
                XmlTriviaProcessingInstruction pi = ScanProcessingInstruction(owner, stack.Count > 0 ? stack.Peek() : null, bytes, ref pos, xml11);
                AddNode(pi, stack, root, prolog, epilog);
            }
            else
            {
                XmlTriviaElement? parent = stack.Count > 0 ? stack.Peek() : null;
                XmlTriviaElement element = ScanStartElement(owner, parent, bytes, ref pos, rawAttributesScratch, xml11);
                if (parent is null)
                {
                    root = element;
                }
                else
                {
                    parent.AddChild(element);
                }

                if (!element.IsSelfClosing)
                {
                    stack.Push(element);
                }
            }
        }

        if (root is null || stack.Count != 0)
        {
            throw new FormatException("Document is missing a root element or has unclosed elements.");
        }

        return new ScanResult(hasBom, bomSpan, declaration, prolog, root, epilog);
    }

    private static void AddNode(
        XmlTriviaNode node,
        Stack<XmlTriviaElement> stack,
        XmlTriviaElement? root,
        List<XmlTriviaNode> prolog,
        List<XmlTriviaNode> epilog)
    {
        if (stack.Count > 0)
        {
            stack.Peek().AddChild(node);
        }
        else if (root is null)
        {
            prolog.Add(node);
        }
        else
        {
            epilog.Add(node);
        }
    }

    private static bool IsXmlDeclarationStart(ReadOnlySpan<byte> bytes, int pos) =>
        bytes.Length - pos >= 6
        && bytes[pos..].StartsWith(XmlDeclPrefix)
        && XmlWhitespace.IsXmlWhitespace(bytes[pos + 5]);

    private static XmlTriviaDeclaration ScanDeclaration(XmlTriviaDocument owner, ReadOnlySpan<byte> bytes, ref int pos)
    {
        int start = pos;
        pos += 5; // <?xml

        int relEnd = bytes[pos..].IndexOf(PiEnd);
        if (relEnd < 0)
        {
            throw new FormatException("Unterminated XML declaration.");
        }

        int end = pos + relEnd + 2;
        int cursor = SkipWhitespace(bytes, pos, xml11: false);
        ReadDeclPseudoAttribute(bytes, ref cursor, "version"u8, out XmlTriviaSpan versionSpan, out char versionQuote);

        XmlTriviaSpan encodingSpan = XmlTriviaSpan.Empty;
        char? encodingQuote = null;
        XmlTriviaSpan standaloneSpan = XmlTriviaSpan.Empty;
        char? standaloneQuote = null;

        cursor = SkipWhitespace(bytes, cursor, xml11: false);
        if (cursor < pos + relEnd && bytes[cursor] == (byte)'e')
        {
            ReadDeclPseudoAttribute(bytes, ref cursor, "encoding"u8, out encodingSpan, out char eq);
            encodingQuote = eq;
            cursor = SkipWhitespace(bytes, cursor, xml11: false);
        }

        if (cursor < pos + relEnd && bytes[cursor] == (byte)'s')
        {
            ReadDeclPseudoAttribute(bytes, ref cursor, "standalone"u8, out standaloneSpan, out char sq);
            standaloneQuote = sq;
        }

        pos = end;
        return new XmlTriviaDeclaration(
            owner,
            new XmlTriviaSpan(start, end - start),
            versionSpan,
            versionQuote,
            encodingSpan,
            encodingQuote,
            standaloneSpan,
            standaloneQuote);
    }

    private static void ReadDeclPseudoAttribute(
        ReadOnlySpan<byte> bytes,
        ref int pos,
        ReadOnlySpan<byte> expectedName,
        out XmlTriviaSpan valueSpan,
        out char quoteChar)
    {
        if (!bytes[pos..].StartsWith(expectedName))
        {
            throw new FormatException("Malformed XML declaration pseudo-attribute.");
        }

        pos += expectedName.Length;
        pos = SkipWhitespace(bytes, pos, xml11: false);
        if (pos >= bytes.Length || bytes[pos] != (byte)'=')
        {
            throw new FormatException("Expected '=' in XML declaration pseudo-attribute.");
        }

        pos++;
        pos = SkipWhitespace(bytes, pos, xml11: false);
        byte q = bytes[pos];
        if (q is not ((byte)'"' or (byte)'\''))
        {
            throw new FormatException("Expected quote in XML declaration pseudo-attribute.");
        }

        quoteChar = (char)q;
        int valStart = pos + 1;
        int relClose = bytes[valStart..].IndexOf(q);
        if (relClose < 0)
        {
            throw new FormatException("Unterminated XML declaration pseudo-attribute value.");
        }

        valueSpan = new XmlTriviaSpan(valStart, relClose);
        pos = valStart + relClose + 1;
    }

    private static XmlTriviaComment ScanComment(XmlTriviaDocument owner, XmlTriviaElement? parent, ReadOnlySpan<byte> bytes, ref int pos)
    {
        int start = pos;
        int contentStart = start + 4;
        int relEnd = bytes[contentStart..].IndexOf(CommentEnd);
        if (relEnd < 0)
        {
            throw new FormatException("Unterminated XML comment.");
        }

        int end = contentStart + relEnd + 3;
        pos = end;
        return new XmlTriviaComment(owner, parent, new XmlTriviaSpan(start, end - start), new XmlTriviaSpan(contentStart, relEnd));
    }

    private static XmlTriviaCData ScanCData(XmlTriviaDocument owner, XmlTriviaElement parent, ReadOnlySpan<byte> bytes, ref int pos)
    {
        int start = pos;
        int contentStart = start + 9;
        int relEnd = bytes[contentStart..].IndexOf(CDataEnd);
        if (relEnd < 0)
        {
            throw new FormatException("Unterminated CDATA section.");
        }

        int end = contentStart + relEnd + 3;
        pos = end;
        return new XmlTriviaCData(owner, parent, new XmlTriviaSpan(start, end - start), new XmlTriviaSpan(contentStart, relEnd));
    }

    private static XmlTriviaProcessingInstruction ScanProcessingInstruction(
        XmlTriviaDocument owner,
        XmlTriviaElement? parent,
        ReadOnlySpan<byte> bytes,
        ref int pos,
        bool xml11)
    {
        int start = pos;
        int targetStart = start + 2;
        int cursor = targetStart;
        while (cursor < bytes.Length)
        {
            byte b = bytes[cursor];
            if (IsXmlWhitespaceAt(bytes, cursor, xml11, out _) || (b == (byte)'?' && cursor + 1 < bytes.Length && bytes[cursor + 1] == (byte)'>'))
            {
                break;
            }

            cursor++;
        }

        var targetSpan = new XmlTriviaSpan(targetStart, cursor - targetStart);
        int dataStart = SkipWhitespace(bytes, cursor, xml11);
        int relEnd = bytes[dataStart..].IndexOf(PiEnd);
        if (relEnd < 0)
        {
            throw new FormatException("Unterminated processing instruction.");
        }

        var dataSpan = new XmlTriviaSpan(dataStart, relEnd);
        int end = dataStart + relEnd + 2;
        pos = end;
        return new XmlTriviaProcessingInstruction(owner, parent, new XmlTriviaSpan(start, end - start), targetSpan, dataSpan);
    }

    private static XmlTriviaElement ScanStartElement(
        XmlTriviaDocument owner,
        XmlTriviaElement? parent,
        ReadOnlySpan<byte> bytes,
        ref int pos,
        List<RawAttributeInfo> rawAttributes,
        bool xml11)
    {
        int openStart = pos;
        pos++; // '<'
        int nameStart = pos;
        pos = SkipName(bytes, pos, xml11);
        var nameSpan = new XmlTriviaSpan(nameStart, pos - nameStart);

        rawAttributes.Clear();
        XmlTriviaSpan closingTriviaSpan;
        bool isSelfClosing;

        while (true)
        {
            int triviaStart = pos;
            pos = SkipWhitespace(bytes, pos, xml11);
            var leadingTrivia = new XmlTriviaSpan(triviaStart, pos - triviaStart);

            if (pos >= bytes.Length)
            {
                throw new FormatException("Unterminated start tag.");
            }

            byte b = bytes[pos];
            if (b == (byte)'>')
            {
                closingTriviaSpan = leadingTrivia;
                isSelfClosing = false;
                pos++;
                break;
            }

            if (b == (byte)'/')
            {
                closingTriviaSpan = leadingTrivia;
                isSelfClosing = true;
                pos += 2; // '/>'
                break;
            }

            int attrNameStart = pos;
            pos = SkipName(bytes, pos, xml11);
            var attrNameSpan = new XmlTriviaSpan(attrNameStart, pos - attrNameStart);

            int eqStart = pos;
            pos = SkipWhitespace(bytes, pos, xml11);
            if (pos >= bytes.Length || bytes[pos] != (byte)'=')
            {
                throw new FormatException("Expected '=' after attribute name.");
            }

            pos++;
            pos = SkipWhitespace(bytes, pos, xml11);
            var equalsTrivia = new XmlTriviaSpan(eqStart, pos - eqStart);

            byte quoteByte = bytes[pos];
            if (quoteByte is not ((byte)'"' or (byte)'\''))
            {
                throw new FormatException("Expected quote starting attribute value.");
            }

            int valStart = pos + 1;
            int relClose = bytes[valStart..].IndexOf(quoteByte);
            if (relClose < 0)
            {
                throw new FormatException("Unterminated attribute value.");
            }

            var rawValueSpan = new XmlTriviaSpan(valStart, relClose);
            pos = valStart + relClose + 1;
            rawAttributes.Add(new RawAttributeInfo(leadingTrivia, attrNameSpan, equalsTrivia, (char)quoteByte, rawValueSpan));
        }

        var openTagSpan = new XmlTriviaSpan(openStart, pos - openStart);
        XmlTriviaAttribute[] attributes = rawAttributes.Count == 0
            ? []
            : new XmlTriviaAttribute[rawAttributes.Count];
        var element = new XmlTriviaElement(owner, parent, openTagSpan, nameSpan, closingTriviaSpan, isSelfClosing, attributes);
        for (int i = 0; i < rawAttributes.Count; i++)
        {
            RawAttributeInfo info = rawAttributes[i];
            attributes[i] = new XmlTriviaAttribute(
                owner,
                element,
                info.LeadingTrivia,
                info.Name,
                info.EqualsTrivia,
                info.QuoteChar,
                info.RawValue);
        }

        return element;
    }

    private static int SkipName(ReadOnlySpan<byte> bytes, int pos, bool xml11)
    {
        while (pos < bytes.Length)
        {
            byte b = bytes[pos];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'=' or (byte)'/' or (byte)'>')
            {
                break;
            }

            if (xml11 && IsXml11LineEndAt(bytes, pos, out _))
            {
                break;
            }

            pos++;
        }

        return pos;
    }

    private static int SkipWhitespace(ReadOnlySpan<byte> bytes, int pos, bool xml11)
    {
        while (pos < bytes.Length)
        {
            int rel = bytes[pos..].IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues);
            if (rel < 0)
            {
                return bytes.Length;
            }

            pos += rel;
            if (xml11 && IsXml11LineEndAt(bytes, pos, out int len))
            {
                pos += len;
                continue;
            }

            break;
        }

        return pos;
    }

    private static bool IsAllWhitespace(ReadOnlySpan<byte> span, bool xml11) =>
        SkipWhitespace(span, 0, xml11) == span.Length;

    private static bool IsXmlWhitespaceAt(ReadOnlySpan<byte> bytes, int pos, bool xml11, out int byteLen)
    {
        if (pos < bytes.Length && XmlWhitespace.IsXmlWhitespace(bytes[pos]))
        {
            byteLen = 1;
            return true;
        }

        if (xml11 && IsXml11LineEndAt(bytes, pos, out byteLen))
        {
            return true;
        }

        byteLen = 0;
        return false;
    }

    private static bool IsXml11LineEndAt(ReadOnlySpan<byte> bytes, int pos, out int byteLen)
    {
        byte b = bytes[pos];
        if (b == 0xC2 && pos + 1 < bytes.Length && bytes[pos + 1] == 0x85)
        {
            byteLen = 2;
            return true;
        }

        if (b == 0xE2 && pos + 2 < bytes.Length && bytes[pos + 1] == 0x80 && bytes[pos + 2] == 0xA8)
        {
            byteLen = 3;
            return true;
        }

        byteLen = 0;
        return false;
    }

    private readonly record struct RawAttributeInfo(
        XmlTriviaSpan LeadingTrivia,
        XmlTriviaSpan Name,
        XmlTriviaSpan EqualsTrivia,
        char QuoteChar,
        XmlTriviaSpan RawValue);

    internal readonly record struct ScanResult(
        bool HasUtf8Bom,
        XmlTriviaSpan BomSpan,
        XmlTriviaDeclaration? Declaration,
        List<XmlTriviaNode> PrologNodes,
        XmlTriviaElement Root,
        List<XmlTriviaNode> EpilogNodes);
}
