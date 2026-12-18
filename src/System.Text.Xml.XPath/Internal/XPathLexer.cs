using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace System.Text.Xml.XPath.Internal;

internal enum XPathTokenKind : byte
{
    EndOfInput = 0,
    LeftParen,
    RightParen,
    LeftBracket,
    RightBracket,
    Dot,
    DotDot,
    At,
    Comma,
    DoubleColon,
    Slash,
    DoubleSlash,
    Pipe,
    Plus,
    Minus,
    Multiply,
    Equal,
    NotEqual,
    LessThan,
    LessOrEqual,
    GreaterThan,
    GreaterOrEqual,
    And,
    Or,
    Mod,
    Div,
    Number,
    Literal,
    Variable,       // $prefix:local or $local
    NameTest,       // *, prefix:*, prefix:local, or local
    AxisName,       // child, descendant, etc. followed by ::
    NodeType,       // node, text, comment, processing-instruction followed by (
    FunctionName,   // qname followed by (
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPathToken(
    XPathTokenKind kind,
    int position,
    int start,
    int length,
    int colonOffset = -1,
    double numberValue = 0.0)
{
    public readonly XPathTokenKind Kind = kind;
    public readonly int Position = position;
    public readonly int Start = start;
    public readonly int Length = length;
    public readonly int ColonOffset = colonOffset; // Relative to Start, or -1 if no prefix
    public readonly double NumberValue = numberValue;

    public ReadOnlySpan<char> GetSpan(string source) => source.AsSpan(Start, Length);

    public ReadOnlySpan<char> GetPrefixSpan(string source) =>
        ColonOffset < 0 ? ReadOnlySpan<char>.Empty : source.AsSpan(Start, ColonOffset);

    public ReadOnlySpan<char> GetLocalNameSpan(string source) =>
        ColonOffset < 0
            ? source.AsSpan(Start, Length)
            : source.AsSpan(Start + ColonOffset + 1, Length - ColonOffset - 1);

    public string GetString(string source) =>
        Start == 0 && Length == source.Length ? source : source.Substring(Start, Length);

    public void GetQNameParts(string source, out string prefix, out string localName)
    {
        if (ColonOffset < 0)
        {
            prefix = string.Empty;
            localName = Start == 0 && Length == source.Length ? source : source.Substring(Start, Length);
        }
        else
        {
            prefix = source.Substring(Start, ColonOffset);
            localName = source.Substring(Start + ColonOffset + 1, Length - ColonOffset - 1);
        }
    }
}

/// <summary>Zero-allocation span tokenizer implementing W3C XPath 1.0 §3.7 lexical disambiguation.</summary>
internal ref struct XPathLexer
{
    private readonly ReadOnlySpan<char> _source;
    private int _pos;
    private XPathTokenKind _prevKind;
    private bool _hasPrev;

    public XPathLexer(ReadOnlySpan<char> source)
    {
        _source = source;
        _pos = 0;
        _prevKind = XPathTokenKind.EndOfInput;
        _hasPrev = false;
    }

    public XPathToken NextToken()
    {
        SkipWhitespace();
        if (_pos >= _source.Length)
            return Emit(new XPathToken(XPathTokenKind.EndOfInput, _pos, _pos, 0));

        int start = _pos;
        char c = _source[_pos];

        switch (c)
        {
            case '(': _pos++; return Emit(new XPathToken(XPathTokenKind.LeftParen, start, start, 1));
            case ')': _pos++; return Emit(new XPathToken(XPathTokenKind.RightParen, start, start, 1));
            case '[': _pos++; return Emit(new XPathToken(XPathTokenKind.LeftBracket, start, start, 1));
            case ']': _pos++; return Emit(new XPathToken(XPathTokenKind.RightBracket, start, start, 1));
            case '@': _pos++; return Emit(new XPathToken(XPathTokenKind.At, start, start, 1));
            case ',': _pos++; return Emit(new XPathToken(XPathTokenKind.Comma, start, start, 1));
            case '|': _pos++; return Emit(new XPathToken(XPathTokenKind.Pipe, start, start, 1));
            case '+': _pos++; return Emit(new XPathToken(XPathTokenKind.Plus, start, start, 1));
            case '-': _pos++; return Emit(new XPathToken(XPathTokenKind.Minus, start, start, 1));
            case '=': _pos++; return Emit(new XPathToken(XPathTokenKind.Equal, start, start, 1));

            case '.':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '.')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.DotDot, start, start, 2));
                }
                if (_pos + 1 < _source.Length && char.IsAsciiDigit(_source[_pos + 1]))
                    return Emit(ScanNumber(start));
                _pos++;
                return Emit(new XPathToken(XPathTokenKind.Dot, start, start, 1));

            case '/':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '/')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.DoubleSlash, start, start, 2));
                }
                _pos++;
                return Emit(new XPathToken(XPathTokenKind.Slash, start, start, 1));

            case ':':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == ':')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.DoubleColon, start, start, 2));
                }
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_UNEXPECTED_CHAR",
                    string.Create(CultureInfo.InvariantCulture, $"Unexpected ':' at position {start}."),
                    start);

            case '!':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '=')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.NotEqual, start, start, 2));
                }
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_UNEXPECTED_CHAR",
                    string.Create(CultureInfo.InvariantCulture, $"Unexpected '!' at position {start}."),
                    start);

            case '<':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '=')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.LessOrEqual, start, start, 2));
                }
                _pos++;
                return Emit(new XPathToken(XPathTokenKind.LessThan, start, start, 1));

            case '>':
                if (_pos + 1 < _source.Length && _source[_pos + 1] == '=')
                {
                    _pos += 2;
                    return Emit(new XPathToken(XPathTokenKind.GreaterOrEqual, start, start, 2));
                }
                _pos++;
                return Emit(new XPathToken(XPathTokenKind.GreaterThan, start, start, 1));

            case '*':
                _pos++;
                if (IsOperatorContext())
                    return Emit(new XPathToken(XPathTokenKind.Multiply, start, start, 1));
                return Emit(new XPathToken(XPathTokenKind.NameTest, start, start, 1));

            case '"':
            case '\'':
                return Emit(ScanLiteral(start, c));

            case '$':
                return Emit(ScanVariable(start));

            default:
                if (char.IsAsciiDigit(c))
                    return Emit(ScanNumber(start));
                if (TryConsumeNcNameStart())
                    return Emit(ScanNameOrKeyword(start));
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_UNEXPECTED_CHAR",
                    string.Create(CultureInfo.InvariantCulture, $"Unexpected character '{c}' at position {start}."),
                    start);
        }
    }

    private XPathToken Emit(XPathToken token)
    {
        _prevKind = token.Kind;
        _hasPrev = true;
        return token;
    }

    private readonly bool IsOperatorContext()
    {
        if (!_hasPrev)
            return false;

        return _prevKind is not (
            XPathTokenKind.At or
            XPathTokenKind.DoubleColon or
            XPathTokenKind.LeftParen or
            XPathTokenKind.LeftBracket or
            XPathTokenKind.Comma or
            XPathTokenKind.And or
            XPathTokenKind.Or or
            XPathTokenKind.Mod or
            XPathTokenKind.Div or
            XPathTokenKind.Multiply or
            XPathTokenKind.Slash or
            XPathTokenKind.DoubleSlash or
            XPathTokenKind.Pipe or
            XPathTokenKind.Plus or
            XPathTokenKind.Minus or
            XPathTokenKind.Equal or
            XPathTokenKind.NotEqual or
            XPathTokenKind.LessThan or
            XPathTokenKind.LessOrEqual or
            XPathTokenKind.GreaterThan or
            XPathTokenKind.GreaterOrEqual);
    }

    private void SkipWhitespace()
    {
        while (_pos < _source.Length && XmlXPathValue.IsXmlWhitespace(_source[_pos]))
            _pos++;
    }

    private XPathToken ScanLiteral(int start, char quote)
    {
        _pos++; // skip opening quote
        int contentStart = _pos;
        int relEnd = _source[contentStart..].IndexOf(quote);
        if (relEnd < 0)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidExpression,
                "STX_XPATH_UNTERMINATED_LITERAL",
                string.Create(CultureInfo.InvariantCulture, $"Unterminated string literal starting at position {start}."),
                start);
        }
        _pos = contentStart + relEnd + 1; // skip closing quote
        return new XPathToken(XPathTokenKind.Literal, start, contentStart, relEnd);
    }

    private XPathToken ScanNumber(int start)
    {
        while (_pos < _source.Length && char.IsAsciiDigit(_source[_pos]))
            _pos++;
        if (_pos < _source.Length && _source[_pos] == '.')
        {
            _pos++;
            while (_pos < _source.Length && char.IsAsciiDigit(_source[_pos]))
                _pos++;
        }

        int len = _pos - start;
        if (!double.TryParse(_source.Slice(start, len), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double val))
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidExpression,
                "STX_XPATH_INVALID_NUMBER",
                string.Create(CultureInfo.InvariantCulture, $"Invalid numeric literal at position {start}."),
                start);
        }

        return new XPathToken(XPathTokenKind.Number, start, start, len, numberValue: val);
    }

    private XPathToken ScanVariable(int start)
    {
        _pos++; // skip '$'
        int nameStart = _pos;
        if (!TryConsumeNcNameStart())
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidExpression,
                "STX_XPATH_INVALID_VARIABLE",
                string.Create(CultureInfo.InvariantCulture, $"Expected variable name after '$' at position {start}."),
                start);
        }

        ScanNcNameContinuation();
        int colonOffset = -1;
        if (_pos < _source.Length && _source[_pos] == ':')
        {
            colonOffset = _pos - nameStart;
            _pos++;
            if (!TryConsumeNcNameStart())
            {
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_INVALID_VARIABLE",
                    string.Create(CultureInfo.InvariantCulture, $"Invalid qualified variable name at position {start}."),
                    start);
            }
            ScanNcNameContinuation();
        }

        return new XPathToken(XPathTokenKind.Variable, start, nameStart, _pos - nameStart, colonOffset);
    }

    private XPathToken ScanNameOrKeyword(int start)
    {
        ScanNcNameContinuation();
        int firstEnd = _pos;
        ReadOnlySpan<char> firstPart = _source.Slice(start, firstEnd - start);

        // XPath 1.0 §3.7: OperatorName takes precedence when in operator context (before looking for ':' or '(').
        if (IsOperatorContext())
        {
            if (firstPart is "and") return new XPathToken(XPathTokenKind.And, start, start, 3);
            if (firstPart is "or") return new XPathToken(XPathTokenKind.Or, start, start, 2);
            if (firstPart is "mod") return new XPathToken(XPathTokenKind.Mod, start, start, 3);
            if (firstPart is "div") return new XPathToken(XPathTokenKind.Div, start, start, 3);
        }

        // Check for single ':' (QName or prefix:*), NOT '::' (AxisName).
        int colonOffset = -1;
        bool isPrefixWildcard = false;
        if (_pos < _source.Length && _source[_pos] == ':' && (_pos + 1 >= _source.Length || _source[_pos + 1] != ':'))
        {
            colonOffset = _pos - start;
            _pos++;
            if (_pos < _source.Length && _source[_pos] == '*')
            {
                _pos++;
                isPrefixWildcard = true;
            }
            else if (TryConsumeNcNameStart())
            {
                ScanNcNameContinuation();
            }
            else
            {
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_INVALID_QNAME",
                    string.Create(CultureInfo.InvariantCulture, $"Invalid QName at position {start}."),
                    start);
            }
        }

        int totalLen = _pos - start;

        // Peek past whitespace for '(' or '::' (without consuming whitespace).
        int peek = _pos;
        while (peek < _source.Length && XmlXPathValue.IsXmlWhitespace(_source[peek]))
            peek++;

        if (!isPrefixWildcard && peek < _source.Length && _source[peek] == '(')
        {
            if (colonOffset < 0 && IsNodeTypeName(firstPart))
                return new XPathToken(XPathTokenKind.NodeType, start, start, totalLen);
            return new XPathToken(XPathTokenKind.FunctionName, start, start, totalLen, colonOffset);
        }

        if (colonOffset < 0 && peek + 1 < _source.Length && _source[peek] == ':' && _source[peek + 1] == ':')
        {
            return new XPathToken(XPathTokenKind.AxisName, start, start, totalLen);
        }

        return new XPathToken(XPathTokenKind.NameTest, start, start, totalLen, colonOffset);
    }

    private bool TryConsumeNcNameStart()
    {
        if (_pos >= _source.Length)
            return false;

        char c = _source[_pos];
        if (c < 0x80)
        {
            if (!IsAsciiNcNameStart(c))
                return false;
            _pos++;
            return true;
        }

        if (Rune.DecodeFromUtf16(_source[_pos..], out Rune rune, out int consumed) != OperationStatus.Done ||
            !XmlName.IsNameStartChar(rune))
        {
            return false;
        }

        _pos += consumed;
        return true;
    }

    private void ScanNcNameContinuation()
    {
        while (_pos < _source.Length)
        {
            char c = _source[_pos];
            if (c < 0x80)
            {
                if (!IsAsciiNcNameChar(c))
                    return;
                _pos++;
            }
            else
            {
                if (Rune.DecodeFromUtf16(_source[_pos..], out Rune rune, out int consumed) != OperationStatus.Done ||
                    !XmlName.IsNameChar(rune))
                {
                    return;
                }
                _pos += consumed;
            }
        }
    }

    private static bool IsNodeTypeName(ReadOnlySpan<char> name) =>
        name is "node" or "text" or "comment" or "processing-instruction";

    private static bool IsAsciiNcNameStart(char c) =>
        (uint)(c - 'a') <= ('z' - 'a') ||
        (uint)(c - 'A') <= ('Z' - 'A') ||
        c == '_';

    private static bool IsAsciiNcNameChar(char c) =>
        (uint)(c - 'a') <= ('z' - 'a') ||
        (uint)(c - 'A') <= ('Z' - 'A') ||
        (uint)(c - '0') <= ('9' - '0') ||
        c is '_' or '-' or '.';
}
