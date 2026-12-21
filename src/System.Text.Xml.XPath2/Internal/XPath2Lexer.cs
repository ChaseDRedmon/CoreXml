using System.Runtime.InteropServices;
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
internal readonly struct XPath2Token(
    XPath2TokenKind kind,
    int position,
    int length,
    int extra = 0,
    byte flags = 0)
{
    internal const byte FlagEscapedString = 1;
    internal const byte FlagWildcardLocal = 2;

    internal readonly int Position = position;
    internal readonly int Length = length;
    internal readonly int Extra = extra; // EQName URI length
    internal readonly XPath2TokenKind Kind = kind;
    internal readonly byte Flags = flags;

    internal ReadOnlySpan<char> GetSpan(string source) => Kind switch
    {
        XPath2TokenKind.StringLiteral => source.AsSpan(Position + 1, Length),
        XPath2TokenKind.EQName => source.AsSpan(Position + 2 + Extra + 1, Length),
        _ => source.AsSpan(Position, Length),
    };

    internal string GetString(string source)
    {
        if (Kind == XPath2TokenKind.EQName)
        {
            if ((Flags & FlagWildcardLocal) != 0) return "*";
            int localStart = Position + 2 + Extra + 1;
            return Length == 0 ? string.Empty : source.Substring(localStart, Length);
        }
        if (Kind == XPath2TokenKind.StringLiteral)
        {
            if (Length == 0) return string.Empty;
            int contentStart = Position + 1;
            if ((Flags & FlagEscapedString) == 0)
                return source.Substring(contentStart, Length);
            return UnescapeStringLiteral(source, contentStart, Length, source[Position]);
        }
        return Length == 0 ? string.Empty : Position == 0 && Length == source.Length ? source : source.Substring(Position, Length);
    }

    internal ReadOnlySpan<char> GetNamespaceUriSpan(string source) =>
        Kind == XPath2TokenKind.EQName && Extra > 0 ? source.AsSpan(Position + 2, Extra) : ReadOnlySpan<char>.Empty;

    internal string GetNamespaceUri(string source) =>
        Kind == XPath2TokenKind.EQName && Extra > 0 ? source.Substring(Position + 2, Extra) : string.Empty;

    internal string GetDisplayText(string source) =>
        Kind == XPath2TokenKind.Eof ? "<end>" : GetString(source);

    private static string UnescapeStringLiteral(string source, int start, int length, char quote)
    {
        ReadOnlySpan<char> raw = source.AsSpan(start, length);
        int decodedLen = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == quote && i + 1 < raw.Length && raw[i + 1] == quote)
                i++;
            decodedLen++;
        }
        return string.Create(decodedLen, (source, start, length, quote), static (dst, state) =>
        {
            ReadOnlySpan<char> s = state.source.AsSpan(state.start, state.length);
            int w = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                dst[w++] = ch;
                if (ch == state.quote && i + 1 < s.Length && s[i + 1] == state.quote)
                    i++;
            }
        });
    }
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
            return new XPath2Token(XPath2TokenKind.Eof, start, 0);

        char c = _source[_pos];

        switch (c)
        {
            case '(': _pos++; return new XPath2Token(XPath2TokenKind.LParen, start, 1);
            case ')': _pos++; return new XPath2Token(XPath2TokenKind.RParen, start, 1);
            case '[': _pos++; return new XPath2Token(XPath2TokenKind.LBracket, start, 1);
            case ']': _pos++; return new XPath2Token(XPath2TokenKind.RBracket, start, 1);
            case '{': _pos++; return new XPath2Token(XPath2TokenKind.LBrace, start, 1);
            case '}': _pos++; return new XPath2Token(XPath2TokenKind.RBrace, start, 1);
            case ',': _pos++; return new XPath2Token(XPath2TokenKind.Comma, start, 1);
            case '@': _pos++; return new XPath2Token(XPath2TokenKind.At, start, 1);
            case '$': _pos++; return new XPath2Token(XPath2TokenKind.Dollar, start, 1);
            case '*': _pos++; return new XPath2Token(XPath2TokenKind.Star, start, 1);
            case '+': _pos++; return new XPath2Token(XPath2TokenKind.Plus, start, 1);
            case '-': _pos++; return new XPath2Token(XPath2TokenKind.Minus, start, 1);
            case '?': _pos++; return new XPath2Token(XPath2TokenKind.Question, start, 1);
            case '.':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '.')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.DotDot, start, 2);
                }
                if (_pos + 1 < _source.Length && IsAsciiDigit(_source[_pos + 1]))
                    return ReadNumber();
                _pos++;
                return new XPath2Token(XPath2TokenKind.Dot, start, 1);
            case '/':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '/')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.SlashSlash, start, 2);
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Slash, start, 1);
            case '=':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '>')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.Arrow, start, 2);
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Eq, start, 1);
            case '!':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '=')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.Ne, start, 2);
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Bang, start, 1);
            case '<':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Le, start, 2); }
                    if (next == '<') { _pos += 2; return new XPath2Token(XPath2TokenKind.NodeBefore, start, 2); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Lt, start, 1);
            case '>':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Ge, start, 2); }
                    if (next == '>') { _pos += 2; return new XPath2Token(XPath2TokenKind.NodeAfter, start, 2); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Gt, start, 1);
            case '|':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '|')
                {
                    _pos += 2;
                    return new XPath2Token(XPath2TokenKind.PipePipe, start, 2);
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Pipe, start, 1);
            case ':':
                if (_pos + 1 < _source.Length)
                {
                    char next = _source[_pos + 1];
                    if (next == ':') { _pos += 2; return new XPath2Token(XPath2TokenKind.ColonColon, start, 2); }
                    if (next == '=') { _pos += 2; return new XPath2Token(XPath2TokenKind.Assign, start, 2); }
                }
                _pos++;
                return new XPath2Token(XPath2TokenKind.Colon, start, 1);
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
        int contentStart = _pos;
        bool hasEscaped = false;

        while (_pos < _source.Length)
        {
            if (_source[_pos] == quote)
            {
                if (_pos + 1 < _source.Length && _source[_pos + 1] == quote)
                {
                    hasEscaped = true;
                    _pos += 2;
                    continue;
                }

                int contentLen = _pos - contentStart;
                _pos++;
                return new XPath2Token(
                    XPath2TokenKind.StringLiteral,
                    start,
                    contentLen,
                    flags: hasEscaped ? XPath2Token.FlagEscapedString : (byte)0);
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

        XPath2TokenKind kind = isDouble
            ? XPath2TokenKind.DoubleLiteral
            : isDecimal
                ? XPath2TokenKind.DecimalLiteral
                : XPath2TokenKind.IntegerLiteral;
        return new XPath2Token(kind, start, _pos - start);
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
        int uriLength = _pos - uriStart;
        _pos++; // consume }

        if (_pos < _source.Length && _source[_pos] == '*')
        {
            _pos++;
            return new XPath2Token(XPath2TokenKind.EQName, start, 1, uriLength, flags: XPath2Token.FlagWildcardLocal);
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
        return new XPath2Token(XPath2TokenKind.EQName, start, _pos - localStart, uriLength);
    }

    private XPath2Token ReadNCName()
    {
        int start = _pos;
        _pos++;
        while (_pos < _source.Length && IsNCNameChar(_source[_pos]))
            _pos++;
        return new XPath2Token(XPath2TokenKind.Name, start, _pos - start);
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
