using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml.XPath;

namespace System.Text.Xml.XPath2.Internal;

internal enum XPath2TokenKind : byte
{
    Eof = 0,
    Name = 1,            // NCName or keyword
    EQName = 2,          // Q{uri}local
    StringLiteral = 3,
    IntegerLiteral = 4,
    DecimalLiteral = 5,
    DoubleLiteral = 6,
    LParen = 7,
    RParen = 8,
    LBracket = 9,
    RBracket = 10,
    Comma = 11,
    Dot = 12,
    DotDot = 13,
    Slash = 14,
    SlashSlash = 15,
    At = 16,
    Dollar = 17,
    Star = 18,
    Plus = 19,
    Minus = 20,
    Eq = 21,
    Ne = 22,
    Lt = 23,
    Le = 24,
    Gt = 25,
    Ge = 26,
    Pipe = 27,
    PipePipe = 28,
    Colon = 29,
    ColonColon = 30,
    Assign = 31,         // :=
    Arrow = 32,          // =>
    Bang = 33,           // !
    Question = 34,       // ?
    NodeBefore = 35,     // <<
    NodeAfter = 36,      // >>
    LBrace = 37,
    RBrace = 38,
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2Token(XPath2TokenKind kind, int position, string text, string? namespaceUri = null)
{
    internal XPath2TokenKind Kind { get; } = kind;
    internal int Position { get; } = position;
    internal string Text { get; } = text;
    internal string? NamespaceUri { get; } = namespaceUri;
}

internal struct XPath2Lexer(string source)
{
    private readonly string _source = source;
    private int _pos;

    internal readonly int Position => _pos;

    internal XPath2Token NextToken()
    {
        SkipWhitespaceAndComments();
        int start = _pos;
        if (_pos >= _source.Length)
            return new XPath2Token(XPath2TokenKind.Eof, start, string.Empty);

        char c = _source[_pos];

        switch (c)
        {
            case '(': _pos++; return new XPath2Token(XPath2TokenKind.LParen, start, "(");
            case ')': _pos++; return new XPath2Token(XPath2TokenKind.RParen, start, ")");
            case '[': _pos++; return new XPath2Token(XPath2TokenKind.LBracket, start, "[");
            case ']': _pos++; return new XPath2Token(XPath2TokenKind.RBracket, start, "]");
            case '{': _pos++; return new XPath2Token(XPath2TokenKind.LBrace, start, "{");
            case '}': _pos++; return new XPath2Token(XPath2TokenKind.RBrace, start, "}");
            case ',': _pos++; return new XPath2Token(XPath2TokenKind.Comma, start, ",");
            case '@': _pos++; return new XPath2Token(XPath2TokenKind.At, start, "@");
            case '$': _pos++; return new XPath2Token(XPath2TokenKind.Dollar, start, "$");
            case '*': _pos++; return new XPath2Token(XPath2TokenKind.Star, start, "*");
            case '+': _pos++; return new XPath2Token(XPath2TokenKind.Plus, start, "+");
            case '-': _pos++; return new XPath2Token(XPath2TokenKind.Minus, start, "-");
            case '?': _pos++; return new XPath2Token(XPath2TokenKind.Question, start, "?");
            case '.':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '.')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.DotDot, start, "..");
                }
                if (_pos + 1 < _source.Length && IsAsciiDigit(_source[_pos + 1]))
                    return ReadNumber();
                _pos++;
                return new XPath2Token(XPath2TokenKind.Dot, start, ".");
            case '/':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '/')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.SlashSlash, start, "//");
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Slash, start, "/");
            case '=':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '>')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.Arrow, start, "=>");
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Eq, start, "=");
            case '!':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '=')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.Ne, start, "!=");
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Bang, start, "!");
            case '<':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Le, start, "<="); }
                    if (next == '<') { _pos += 2; return new XPath2Token(XPath2TokenKind.NodeBefore, start, "<<"); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Lt, start, "<");
            case '>':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Ge, start, ">="); }
                    if (next == '>') { _pos += 2; return new XPath2Token(XPath2TokenKind.NodeAfter, start, ">>"); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Gt, start, ">");
            case '|':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '|')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.PipePipe, start, "||");
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Pipe, start, "|");
            case ':':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == ':') { _pos += 2; return new XPath2Token(XPath2TokenKind.ColonColon, start, "::"); }
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Assign, start, ":="); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Colon, start, ":");
            case '\'':
            case '"':
                return ReadStringLiteral(c);
        }

        if (IsAsciiDigit(c))
            return ReadNumber();

        if (c == 'Q' && _pos + 1 < _source.Length && _source[_pos + 1] == '{')
            return ReadEQName();

        if (IsNCNameStart(c))
            return ReadNCName();

        throw new XmlXPathException(
            XmlXPathFailureKind.InvalidExpression,
            "XPST0003",
            $"Unexpected character '{c}' in XPath 2.0 expression.",
            start);
    }

    private void SkipWhitespaceAndComments()
    {
        while (_pos < _source.Length)
        {
            char c = _source[_pos];
            if (XmlWhitespace.IsXmlWhitespace(c))
            {
                _pos++;
                continue;
            }
            if (c == '(' && _pos + 1 < _source.Length && _source[_pos + 1] == ':')
            {
                int commentStart = _pos;
                _pos += 2;
                int depth = 1;
                while (_pos < _source.Length && depth > 0)
                {
                    if (_source[_pos] == '(' && _pos + 1 < _source.Length && _source[_pos + 1] == ':')
                    {
                        depth++;
                        _pos += 2;
                    }
                    else if (_source[_pos] == ':' && _pos + 1 < _source.Length && _source[_pos + 1] == ')')
                    {
                        depth--;
                        _pos += 2;
                    }
                    else
                    {
                        _pos++;
                    }
                }
                if (depth != 0)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "Unterminated XPath 2.0 comment '(: ... :)'.",
                        commentStart);
                }
                continue;
            }
            break;
        }
    }

    private XPath2Token ReadStringLiteral(char quote)
    {
        int start = _pos;
        _pos++; // consume opening quote
        StringBuilder? sb = null;
        int segmentStart = _pos;

        while (_pos < _source.Length)
        {
            char c = _source[_pos];
            if (c == quote)
            {
                if (_pos + 1 < _source.Length && _source[_pos + 1] == quote)
                {
                    sb ??= new StringBuilder();
                    sb.Append(_source, segmentStart, _pos - segmentStart);
                    sb.Append(quote);
                    _pos += 2;
                    segmentStart = _pos;
                    continue;
                }

                string text = sb is null
                    ? _source.Substring(segmentStart, _pos - segmentStart)
                    : sb.Append(_source, segmentStart, _pos - segmentStart).ToString();
                _pos++;
                return new XPath2Token(XPath2TokenKind.StringLiteral, start, text);
            }
            _pos++;
        }

        throw new XmlXPathException(
            XmlXPathFailureKind.InvalidExpression,
            "XPST0003",
            "Unterminated string literal in XPath 2.0 expression.",
            start);
    }

    private XPath2Token ReadNumber()
    {
        int start = _pos;
        bool isDecimal = false;
        bool isDouble = false;

        while (_pos < _source.Length && IsAsciiDigit(_source[_pos]))
            _pos++;

        if (_pos < _source.Length && _source[_pos] == '.' && !(_pos + 1 < _source.Length && _source[_pos + 1] == '.'))
        {
            isDecimal = true;
            _pos++;
            while (_pos < _source.Length && IsAsciiDigit(_source[_pos]))
                _pos++;
        }

        if (_pos < _source.Length && (_source[_pos] == 'e' || _source[_pos] == 'E'))
        {
            isDouble = true;
            _pos++;
            if (_pos < _source.Length && (_source[_pos] == '+' || _source[_pos] == '-'))
                _pos++;
            int expDigits = 0;
            while (_pos < _source.Length && IsAsciiDigit(_source[_pos]))
            {
                _pos++;
                expDigits++;
            }
            if (expDigits == 0)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.InvalidExpression,
                    "XPST0003",
                    "Invalid exponent in numeric literal.",
                    start);
            }
        }

        if (_pos < _source.Length && IsNCNameStart(_source[_pos]))
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                "Numeric literal must be separated from following identifier.",
                _pos);
        }

        string text = _source.Substring(start, _pos - start);
        XPath2TokenKind kind = isDouble
            ? XPath2TokenKind.DoubleLiteral
            : isDecimal
                ? XPath2TokenKind.DecimalLiteral
                : XPath2TokenKind.IntegerLiteral;
        return new XPath2Token(kind, start, text);
    }

    private XPath2Token ReadEQName()
    {
        int start = _pos;
        _pos += 2; // consume Q{
        int uriStart = _pos;
        while (_pos < _source.Length && _source[_pos] != '}')
        {
            if (_source[_pos] == '{')
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.InvalidExpression,
                    "XPST0003",
                    "Nested '{' is not allowed in EQName URI literal.",
                    _pos);
            }
            _pos++;
        }
        if (_pos >= _source.Length)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                "Unterminated EQName URI literal 'Q{...}'.",
                start);
        }
        string uri = _source.Substring(uriStart, _pos - uriStart);
        _pos++; // consume }

        if (_pos < _source.Length && _source[_pos] == '*')
        {
            _pos++;
            return new XPath2Token(XPath2TokenKind.EQName, start, "*", uri);
        }

        int localStart = _pos;
        if (_pos >= _source.Length || !IsNCNameStart(_source[_pos]))
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                "Expected NCName or '*' after EQName 'Q{...}'.",
                _pos);
        }
        _pos++;
        while (_pos < _source.Length && IsNCNameChar(_source[_pos]))
            _pos++;
        string local = _source.Substring(localStart, _pos - localStart);
        return new XPath2Token(XPath2TokenKind.EQName, start, local, uri);
    }

    private XPath2Token ReadNCName()
    {
        int start = _pos;
        _pos++;
        while (_pos < _source.Length && IsNCNameChar(_source[_pos]))
            _pos++;
        return new XPath2Token(XPath2TokenKind.Name, start, _source.Substring(start, _pos - start));
    }

    private static bool IsAsciiDigit(char c) => (uint)(c - '0') <= 9;

    internal static bool IsNCNameStart(char c) =>
        (uint)(c - 'A') <= ('Z' - 'A') ||
        (uint)(c - 'a') <= ('z' - 'a') ||
        c == '_' ||
        (c >= 0xC0 && c <= 0xD6) ||
        (c >= 0xD8 && c <= 0xF6) ||
        (c >= 0xF8 && c <= 0x2FF) ||
        (c >= 0x370 && c <= 0x37D) ||
        (c >= 0x37F && c <= 0x1FFF) ||
        (c >= 0x200C && c <= 0x200D) ||
        (c >= 0x2070 && c <= 0x218F) ||
        (c >= 0x2C00 && c <= 0x2FEF) ||
        (c >= 0x3001 && c <= 0xD7FF) ||
        (c >= 0xF900 && c <= 0xFDCF) ||
        (c >= 0xFDF0 && c <= 0xFFFD);

    internal static bool IsNCNameChar(char c) =>
        IsNCNameStart(c) ||
        IsAsciiDigit(c) ||
        c is '-' or '.' or '\u00B7' ||
        (c >= 0x0300 && c <= 0x036F) ||
        (c >= 0x203F && c <= 0x2040);
}
