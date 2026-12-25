using System.Globalization;
using System.Text;

namespace CoreXml.RelaxNg.Internal;

/// <summary>
/// Recursive-descent ISO/IEC 19757-2 Annex C RELAX NG Compact syntax (.rnc) lexer and parser
/// emitting the exact same internal <see cref="PatternAst"/> representation as <see cref="RelaxNgXmlParser"/>.
/// </summary>
internal static class RelaxNgCompactParser
{
    private enum TokenKind : byte
    {
        Eof = 0,
        Identifier = 1,
        EscapedIdentifier = 2,
        PrefixedName = 3,
        NsWildcard = 4,
        Literal = 5,
        LBrace = 6,
        RBrace = 7,
        LParen = 8,
        RParen = 9,
        LBracket = 10,
        RBracket = 11,
        Comma = 12,
        Pipe = 13,
        Amp = 14,
        Question = 15,
        Star = 16,
        Plus = 17,
        Minus = 18,
        Equals = 19,
        PipeEquals = 20,
        AmpEquals = 21,
        Tilde = 22,
        GtGt = 23,
    }

    private readonly record struct Token(TokenKind Kind, string Text, string Prefix, string Local, int Line, int Column);

    internal static PatternAst Parse(
        string compactText,
        RelaxNgCompilationOptions options,
        string? baseUri,
        HashSet<string> activeIncludes,
        int includeDepth,
        ref int loadedDocuments,
        ref long totalBytes,
        ref int patternCount,
        string? inheritedDefaultNs = null)
    {
        var lexer = new Lexer(compactText, baseUri);
        var parser = new Parser(lexer, options, baseUri, activeIncludes, includeDepth, inheritedDefaultNs);
        return parser.ParseTopLevel(ref loadedDocuments, ref totalBytes, ref patternCount);
    }

    internal static (GrammarPatternAst Grammar, string EffectiveUri) ParseIncludedGrammar(
        string href,
        string? inheritedNs,
        string? baseUri,
        RelaxNgCompilationOptions options,
        HashSet<string> activeIncludes,
        int includeDepth,
        ref int loadedDocuments,
        ref long totalBytes,
        ref int patternCount)
    {
        (ReadOnlyMemory<byte> bytes, string effectiveUri) = RelaxNgXmlParser.LoadResource(href, baseUri, options, activeIncludes, includeDepth, ref loadedDocuments, ref totalBytes);
        try
        {
            string text = DecodeUtf8(bytes.Span);
            PatternAst parsed = Parse(text, options, effectiveUri, activeIncludes, includeDepth + 1, ref loadedDocuments, ref totalBytes, ref patternCount, inheritedNs);
            if (parsed is not GrammarPatternAst grammar)
            {
                throw new RelaxNgException(
                    $"Included RELAX NG compact schema '{href}' must be a grammar (containing start/define/include/div).",
                    RelaxNgErrorCode.CompactSyntaxError,
                    effectiveUri);
            }
            // Caller (MergeIncludes) removes effectiveUri from activeIncludes after recursing into nested includes.
            return (grammar, effectiveUri);
        }
        catch
        {
            activeIncludes.Remove(effectiveUri);
            throw;
        }
    }

    internal static string DecodeUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8[3..];
        try
        {
            return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetString(utf8);
        }
        catch (DecoderFallbackException ex)
        {
            throw new RelaxNgException(
                $"Invalid UTF-8 byte sequence in RELAX NG compact schema: {ex.Message}",
                RelaxNgErrorCode.CompactSyntaxError,
                innerException: ex);
        }
    }

    private sealed class Lexer
    {
        private readonly string _src;
        private readonly string? _baseUri;
        private int _pos;
        private int _line = 1;
        private int _col = 1;

        internal Lexer(string src, string? baseUri)
        {
            if (src.Length > 0 && src[0] == '\uFEFF')
                _pos = 1;
            _src = src;
            _baseUri = baseUri;
        }

        internal Token Next()
        {
            SkipTrivia();
            if (_pos >= _src.Length)
                return new Token(TokenKind.Eof, string.Empty, string.Empty, string.Empty, _line, _col);

            int startLine = _line;
            int startCol = _col;
            char c = _src[_pos];

            switch (c)
            {
                case '{': Advance(); return Simple(TokenKind.LBrace, "{", startLine, startCol);
                case '}': Advance(); return Simple(TokenKind.RBrace, "}", startLine, startCol);
                case '(': Advance(); return Simple(TokenKind.LParen, "(", startLine, startCol);
                case ')': Advance(); return Simple(TokenKind.RParen, ")", startLine, startCol);
                case '[': Advance(); return Simple(TokenKind.LBracket, "[", startLine, startCol);
                case ']': Advance(); return Simple(TokenKind.RBracket, "]", startLine, startCol);
                case ',': Advance(); return Simple(TokenKind.Comma, ",", startLine, startCol);
                case '?': Advance(); return Simple(TokenKind.Question, "?", startLine, startCol);
                case '*': Advance(); return Simple(TokenKind.Star, "*", startLine, startCol);
                case '+': Advance(); return Simple(TokenKind.Plus, "+", startLine, startCol);
                case '-': Advance(); return Simple(TokenKind.Minus, "-", startLine, startCol);
                case '=': Advance(); return Simple(TokenKind.Equals, "=", startLine, startCol);
                case '~': Advance(); return Simple(TokenKind.Tilde, "~", startLine, startCol);
                case '|':
                    Advance();
                    if (Peek() == '=') { Advance(); return Simple(TokenKind.PipeEquals, "|=", startLine, startCol); }
                    return Simple(TokenKind.Pipe, "|", startLine, startCol);
                case '&':
                    Advance();
                    if (Peek() == '=') { Advance(); return Simple(TokenKind.AmpEquals, "&=", startLine, startCol); }
                    return Simple(TokenKind.Amp, "&", startLine, startCol);
                case '>':
                    Advance();
                    if (Peek() == '>') { Advance(); return Simple(TokenKind.GtGt, ">>", startLine, startCol); }
                    throw Error($"Unexpected character '>' in compact syntax.", startLine, startCol);
                case '"' or '\'':
                    return ReadLiteral(startLine, startCol);
                case '\\':
                    return ReadEscapedOrUnicodeIdentifier(startLine, startCol);
                default:
                    if (IsIdentStart(c))
                        return ReadIdentifierOrQName(startLine, startCol);
                    throw Error($"Unexpected character '{c}' in compact syntax.", startLine, startCol);
            }
        }

        private void SkipTrivia()
        {
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (c is ' ' or '\t' or '\r' or '\n')
                {
                    Advance();
                    continue;
                }
                if (c == '#')
                {
                    while (_pos < _src.Length && _src[_pos] is not ('\r' or '\n'))
                        Advance();
                    continue;
                }
                break;
            }
        }

        private Token ReadLiteral(int startLine, int startCol)
        {
            char quote = _src[_pos];
            bool triple = _pos + 2 < _src.Length && _src[_pos + 1] == quote && _src[_pos + 2] == quote;
            if (triple)
            {
                Advance(); Advance(); Advance();
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    if (_src[_pos] == quote && _pos + 2 < _src.Length && _src[_pos + 1] == quote && _src[_pos + 2] == quote)
                    {
                        Advance(); Advance(); Advance();
                        return new Token(TokenKind.Literal, sb.ToString(), string.Empty, string.Empty, startLine, startCol);
                    }
                    if (_src[_pos] == '\\' && Peek(1) == 'x' && Peek(2) == '{')
                    {
                        sb.Append(ReadUnicodeEscape(startLine, startCol));
                        continue;
                    }
                    sb.Append(Advance());
                }
                throw Error("Unterminated triple-quoted string literal.", startLine, startCol);
            }

            Advance();
            var singleSb = new StringBuilder();
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (c == quote)
                {
                    Advance();
                    return new Token(TokenKind.Literal, singleSb.ToString(), string.Empty, string.Empty, startLine, startCol);
                }
                if (c is '\r' or '\n')
                    throw Error("Newline inside single-quoted string literal.", _line, _col);
                if (c == '\\' && Peek(1) == 'x' && Peek(2) == '{')
                {
                    singleSb.Append(ReadUnicodeEscape(_line, _col));
                    continue;
                }
                singleSb.Append(Advance());
            }
            throw Error("Unterminated string literal.", startLine, startCol);
        }

        private string ReadUnicodeEscape(int line, int col)
        {
            // Consume \x{
            Advance(); Advance(); Advance();
            var hex = new StringBuilder();
            while (_pos < _src.Length && _src[_pos] != '}')
            {
                char c = Advance();
                if (!char.IsAsciiHexDigit(c))
                    throw Error($"Invalid hex digit '{c}' in \\x{{...}} escape.", line, col);
                hex.Append(c);
            }
            if (_pos >= _src.Length || _src[_pos] != '}' || hex.Length == 0)
                throw Error("Unterminated or empty \\x{...} escape.", line, col);
            Advance(); // consume '}'
            if (!int.TryParse(hex.ToString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int codePoint) ||
                codePoint < 0 || codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF)
            {
                throw Error($"Invalid Unicode scalar value '\\x{{{hex}}}' in compact syntax.", line, col);
            }
            return char.ConvertFromUtf32(codePoint);
        }

        private Token ReadEscapedOrUnicodeIdentifier(int startLine, int startCol)
        {
            if (Peek(1) == 'x' && Peek(2) == '{')
            {
                var sb = new StringBuilder();
                sb.Append(ReadUnicodeEscape(startLine, startCol));
                while (_pos < _src.Length && IsIdentPart(_src[_pos]))
                    sb.Append(Advance());
                return new Token(TokenKind.Identifier, sb.ToString(), string.Empty, string.Empty, startLine, startCol);
            }

            Advance(); // consume '\'
            string name = ReadIdentChars();
            if (name.Length == 0)
                throw Error("Expected identifier after '\\'.", startLine, startCol);
            return new Token(TokenKind.EscapedIdentifier, name, string.Empty, string.Empty, startLine, startCol);
        }

        private Token ReadIdentifierOrQName(int startLine, int startCol)
        {
            string first = ReadIdentChars();
            if (Peek() == ':')
            {
                Advance(); // consume ':'
                if (Peek() == '*')
                {
                    Advance();
                    return new Token(TokenKind.NsWildcard, first + ":*", first, "*", startLine, startCol);
                }
                string second = ReadIdentChars();
                if (second.Length == 0)
                    throw Error($"Expected local name or '*' after '{first}:'.", _line, _col);
                return new Token(TokenKind.PrefixedName, first + ":" + second, first, second, startLine, startCol);
            }
            return new Token(TokenKind.Identifier, first, string.Empty, string.Empty, startLine, startCol);
        }

        private string ReadIdentChars()
        {
            var sb = new StringBuilder();
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (c == '\\' && Peek(1) == 'x' && Peek(2) == '{')
                {
                    sb.Append(ReadUnicodeEscape(_line, _col));
                    continue;
                }
                if (sb.Length == 0 ? IsIdentStart(c) : IsIdentPart(c))
                    sb.Append(Advance());
                else
                    break;
            }
            return sb.ToString();
        }

        private char Advance()
        {
            char c = _src[_pos++];
            if (c == '\r')
            {
                if (_pos < _src.Length && _src[_pos] == '\n')
                    _pos++;
                _line++;
                _col = 1;
                return '\n';
            }
            if (c == '\n')
            {
                _line++;
                _col = 1;
                return c;
            }
            _col++;
            return c;
        }

        private char Peek(int offset = 0) =>
            _pos + offset < _src.Length ? _src[_pos + offset] : '\0';

        private static Token Simple(TokenKind kind, string text, int line, int col) =>
            new(kind, text, string.Empty, string.Empty, line, col);

        private static bool IsIdentStart(char c) =>
            c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'
                or (>= '\u00C0' and <= '\u00D6') or (>= '\u00D8' and <= '\u00F6')
                or (>= '\u00F8' and <= '\u02FF') or (>= '\u0370' and <= '\u037D')
                or (>= '\u037F' and <= '\u1FFF') or (>= '\u200C' and <= '\u200D')
                or (>= '\u2070' and <= '\u218F') or (>= '\u2C00' and <= '\u2FEF')
                or (>= '\u3001' and <= '\uD7FF') or (>= '\uF900' and <= '\uFDCF')
                or (>= '\uFDF0' and <= '\uFFFD');

        private static bool IsIdentPart(char c) =>
            IsIdentStart(c) || c is '-' or '.' or (>= '0' and <= '9') or '\u00B7'
                or (>= '\u0300' and <= '\u036F') or (>= '\u203F' and <= '\u2040');

        private RelaxNgException Error(string message, int line, int col) =>
            new(message, RelaxNgErrorCode.CompactSyntaxError, _baseUri, line, col);
    }

    private sealed class Parser
    {
        private readonly Lexer _lexer;
        private readonly RelaxNgCompilationOptions _options;
        private readonly string? _baseUri;
        private readonly HashSet<string> _activeIncludes;
        private readonly int _includeDepth;
        private readonly string _inheritedDefaultNs;
        private readonly Dictionary<string, string> _namespaces = new(StringComparer.Ordinal)
        {
            ["xml"] = RelaxNgConstants.XmlNamespace,
        };
        private readonly Dictionary<string, string> _datatypes = new(StringComparer.Ordinal)
        {
            ["xsd"] = RelaxNgConstants.XsdDatatypesNamespace,
        };
        private string _defaultNamespace;
        private Token _current;
        private Token _lookahead;
        private bool _hasLookahead;

        internal Parser(
            Lexer lexer,
            RelaxNgCompilationOptions options,
            string? baseUri,
            HashSet<string> activeIncludes,
            int includeDepth,
            string? inheritedDefaultNs)
        {
            _lexer = lexer;
            _options = options;
            _baseUri = baseUri;
            _activeIncludes = activeIncludes;
            _includeDepth = includeDepth;
            _inheritedDefaultNs = inheritedDefaultNs ?? string.Empty;
            _defaultNamespace = _inheritedDefaultNs;
            _current = _lexer.Next();
        }

        private Token PeekNext()
        {
            if (!_hasLookahead)
            {
                _lookahead = _lexer.Next();
                _hasLookahead = true;
            }
            return _lookahead;
        }

        private Token Consume()
        {
            Token prev = _current;
            if (_hasLookahead)
            {
                _current = _lookahead;
                _hasLookahead = false;
            }
            else
            {
                _current = _lexer.Next();
            }
            return prev;
        }

        private void Expect(TokenKind kind, string expected)
        {
            if (_current.Kind != kind)
                throw Error($"Expected {expected}, found '{_current.Text}' ({_current.Kind}).", _current.Line, _current.Column);
            Consume();
        }

        internal PatternAst ParseTopLevel(ref int loadedDocuments, ref long totalBytes, ref int patternCount)
        {
            ParseDeclarations();
            string? pendingDefault = ParseLeadingAnnotations(depth: 0);

            if (StartsGrammarContent())
            {
                var grammar = new GrammarPatternAst { EffectiveBaseUri = _baseUri, Line = _current.Line, Column = _current.Column };
                ParseGrammarBody(grammar.Starts, grammar.Defines, grammar.Includes, expectRBrace: false, pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth: 0);
                if (_current.Kind != TokenKind.Eof)
                    throw Error($"Unexpected token '{_current.Text}' at end of compact grammar.", _current.Line, _current.Column);
                return grammar;
            }

            PatternAst pat = ParsePattern(pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth: 0);
            if (_current.Kind != TokenKind.Eof)
                throw Error($"Unexpected token '{_current.Text}' at end of compact schema.", _current.Line, _current.Column);
            return pat;
        }

        private void ParseDeclarations()
        {
            while (_current.Kind == TokenKind.Identifier)
            {
                if (IsKeyword("namespace"))
                {
                    Consume();
                    string prefix = ReadPrefixName();
                    Expect(TokenKind.Equals, "'='");
                    string uri = ReadNamespaceUri();
                    _namespaces[prefix] = uri;
                }
                else if (IsKeyword("default"))
                {
                    Consume();
                    if (!IsKeyword("namespace"))
                        throw Error("Expected 'namespace' after 'default'.", _current.Line, _current.Column);
                    Consume();
                    string? prefix = null;
                    if (_current.Kind != TokenKind.Equals)
                        prefix = ReadPrefixName();
                    Expect(TokenKind.Equals, "'='");
                    string uri = ReadNamespaceUri();
                    _defaultNamespace = uri;
                    if (prefix is not null)
                        _namespaces[prefix] = uri;
                }
                else if (IsKeyword("datatypes"))
                {
                    Consume();
                    string prefix = ReadPrefixName();
                    Expect(TokenKind.Equals, "'='");
                    string uri = ReadLiteralConcat();
                    _datatypes[prefix] = uri;
                }
                else
                {
                    break;
                }
            }
        }

        private string ReadPrefixName()
        {
            if (_current.Kind is TokenKind.Identifier or TokenKind.EscapedIdentifier)
                return Consume().Text;
            throw Error($"Expected prefix identifier, found '{_current.Text}'.", _current.Line, _current.Column);
        }

        private string ReadNamespaceUri()
        {
            if (IsKeyword("inherit"))
            {
                Consume();
                return _inheritedDefaultNs;
            }
            return ReadLiteralConcat();
        }

        private bool StartsGrammarContent()
        {
            if (IsKeyword("include") || IsKeyword("div"))
                return true;
            if (IsKeyword("start"))
            {
                TokenKind next = PeekNext().Kind;
                return next is TokenKind.Equals or TokenKind.PipeEquals or TokenKind.AmpEquals;
            }
            if (_current.Kind is TokenKind.Identifier or TokenKind.EscapedIdentifier)
            {
                TokenKind next = PeekNext().Kind;
                return next is TokenKind.Equals or TokenKind.PipeEquals or TokenKind.AmpEquals;
            }
            return false;
        }

        private void ParseGrammarBody(
            List<DefineAst> starts,
            List<DefineAst> defines,
            List<IncludeAst>? includes,
            bool expectRBrace,
            string? initialAnnotationDefault,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            string? pendingDefault = initialAnnotationDefault;
            while (_current.Kind != TokenKind.Eof)
            {
                if (expectRBrace && _current.Kind == TokenKind.RBrace)
                    break;

                if (pendingDefault is null)
                    pendingDefault = ParseLeadingAnnotations(depth + 1);

                if (expectRBrace && _current.Kind == TokenKind.RBrace)
                    break;

                if (IsKeyword("div"))
                {
                    Consume();
                    Expect(TokenKind.LBrace, "'{'");
                    ParseGrammarBody(starts, defines, includes, expectRBrace: true, pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                    Expect(TokenKind.RBrace, "'}'");
                    pendingDefault = null;
                }
                else if (IsKeyword("include"))
                {
                    if (includes is null)
                        throw Error("Nested 'include' inside an include override block is not allowed.", _current.Line, _current.Column);
                    Token kw = Consume();
                    string href = ReadLiteralConcat();
                    string inheritNs = _defaultNamespace;
                    if (IsKeyword("inherit"))
                    {
                        Consume();
                        Expect(TokenKind.Equals, "'='");
                        string pfx = ReadPrefixName();
                        if (!_namespaces.TryGetValue(pfx, out string? resolved))
                            throw Error($"Unbound namespace prefix '{pfx}' in inherit clause.", _current.Line, _current.Column);
                        inheritNs = resolved;
                    }
                    var inc = new IncludeAst
                    {
                        Href = href,
                        InheritedNamespace = inheritNs,
                        Line = kw.Line,
                        Column = kw.Column,
                    };
                    if (_current.Kind == TokenKind.LBrace)
                    {
                        Consume();
                        ParseGrammarBody(inc.StartOverrides, inc.DefineOverrides, includes: null, expectRBrace: true, initialAnnotationDefault: null, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                    }
                    includes.Add(inc);
                    pendingDefault = null;
                }
                else if (IsKeyword("start"))
                {
                    Token kw = Consume();
                    CombineKind combine = ReadAssignOp();
                    PatternAst body = ParsePattern(pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                    starts.Add(new DefineAst { Name = string.Empty, Combine = combine, Body = body, Line = kw.Line, Column = kw.Column });
                    pendingDefault = null;
                }
                else if (_current.Kind is TokenKind.Identifier or TokenKind.EscapedIdentifier)
                {
                    Token nameTok = Consume();
                    CombineKind combine = ReadAssignOp();
                    PatternAst body = ParsePattern(pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                    defines.Add(new DefineAst { Name = nameTok.Text, Combine = combine, Body = body, Line = nameTok.Line, Column = nameTok.Column });
                    pendingDefault = null;
                }
                else
                {
                    throw Error($"Unexpected token '{_current.Text}' in compact grammar body.", _current.Line, _current.Column);
                }
            }
        }

        private CombineKind ReadAssignOp()
        {
            return _current.Kind switch
            {
                TokenKind.Equals => ConsumeKind(CombineKind.None),
                TokenKind.PipeEquals => ConsumeKind(CombineKind.Choice),
                TokenKind.AmpEquals => ConsumeKind(CombineKind.Interleave),
                _ => throw Error($"Expected '=', '|=', or '&=', found '{_current.Text}'.", _current.Line, _current.Column),
            };
        }

        private CombineKind ConsumeKind(CombineKind kind)
        {
            Consume();
            return kind;
        }

        private PatternAst ParsePattern(string? pendingDefault, ref int loadedDocuments, ref long totalBytes, ref int patternCount, int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            PatternAst first = ParseRepeated(pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
            TokenKind op = _current.Kind;
            if (op is not (TokenKind.Comma or TokenKind.Pipe or TokenKind.Amp))
                return first;

            var items = new List<PatternAst> { first };
            while (_current.Kind == op)
            {
                Consume();
                string? branchDefault = ParseLeadingAnnotations(depth + 1);
                items.Add(ParseRepeated(branchDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1));
            }

            if (_current.Kind is TokenKind.Comma or TokenKind.Pipe or TokenKind.Amp)
            {
                throw Error(
                    $"Cannot mix '{op}' and '{_current.Kind}' without parentheses in RELAX NG compact syntax.",
                    _current.Line,
                    _current.Column);
            }

            return op switch
            {
                TokenKind.Comma => RelaxNgXmlTextHelpers.FoldBalanced(items, (l, r) => new GroupPatternAst { Left = l, Right = r, Line = first.Line, Column = first.Column }),
                TokenKind.Pipe => RelaxNgXmlTextHelpers.FoldBalanced(items, (l, r) => new ChoicePatternAst { Left = l, Right = r, Line = first.Line, Column = first.Column }),
                TokenKind.Amp => RelaxNgXmlTextHelpers.FoldBalanced(items, (l, r) => new InterleavePatternAst { Left = l, Right = r, Line = first.Line, Column = first.Column }),
                _ => first,
            };
        }

        private PatternAst ParseRepeated(string? pendingDefault, ref int loadedDocuments, ref long totalBytes, ref int patternCount, int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            PatternAst pat = ParsePrimary(pendingDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
            while (_current.Kind is TokenKind.Question or TokenKind.Star or TokenKind.Plus)
            {
                Token q = Consume();
                CountPattern(ref patternCount, q.Line, q.Column);
                pat = q.Kind switch
                {
                    TokenKind.Question => new OptionalPatternAst { Child = pat, Line = q.Line, Column = q.Column },
                    TokenKind.Star => new ZeroOrMorePatternAst { Child = pat, Line = q.Line, Column = q.Column },
                    TokenKind.Plus => new OneOrMorePatternAst { Child = pat, Line = q.Line, Column = q.Column },
                    _ => pat,
                };
            }
            SkipFollowAnnotations(depth + 1);
            return pat;
        }

        private PatternAst ParsePrimary(string? pendingDefault, ref int loadedDocuments, ref long totalBytes, ref int patternCount, int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            if (pendingDefault is null)
                pendingDefault = ParseLeadingAnnotations(depth + 1);

            int line = _current.Line;
            int col = _current.Column;
            CountPattern(ref patternCount, line, col);

            if (_current.Kind == TokenKind.LParen)
            {
                Consume();
                string? innerDefault = ParseLeadingAnnotations(depth + 1);
                PatternAst inner = ParsePattern(innerDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                Expect(TokenKind.RParen, "')'");
                return inner;
            }

            if (_current.Kind == TokenKind.Literal)
            {
                string val = ReadLiteralConcat();
                return new ValuePatternAst
                {
                    DatatypeLibrary = string.Empty,
                    Type = "token",
                    NamespaceUri = _defaultNamespace,
                    LexicalValue = val,
                    Line = line,
                    Column = col,
                };
            }

            if (_current.Kind == TokenKind.PrefixedName)
            {
                Token dtTok = Consume();
                return ParseDataOrValue(dtTok.Prefix, dtTok.Local, line, col, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
            }

            if (_current.Kind == TokenKind.EscapedIdentifier)
            {
                Token refTok = Consume();
                return new RefPatternAst { Name = refTok.Text, Line = line, Column = col };
            }

            if (_current.Kind == TokenKind.Identifier)
            {
                string kw = _current.Text;
                switch (kw)
                {
                    case "empty":
                        Consume();
                        return EmptyPatternAst.Instance;
                    case "notAllowed":
                        Consume();
                        return NotAllowedPatternAst.Instance;
                    case "text":
                        Consume();
                        return TextPatternAst.Instance;
                    case "element":
                    {
                        Consume();
                        NameClassAst nc = ParseNameClass(isAttribute: false, depth + 1);
                        Expect(TokenKind.LBrace, "'{'");
                        string? bodyDefault = ParseLeadingAnnotations(depth + 1);
                        PatternAst body = ParsePattern(bodyDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                        return new ElementPatternAst { NameClass = nc, Content = body, Line = line, Column = col };
                    }
                    case "attribute":
                    {
                        Consume();
                        NameClassAst nc = ParseNameClass(isAttribute: true, depth + 1);
                        Expect(TokenKind.LBrace, "'{'");
                        string? bodyDefault = ParseLeadingAnnotations(depth + 1);
                        PatternAst body = ParsePattern(bodyDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                        return new AttributePatternAst { NameClass = nc, Content = body, DefaultValue = pendingDefault, Line = line, Column = col };
                    }
                    case "list":
                    {
                        Consume();
                        Expect(TokenKind.LBrace, "'{'");
                        string? bodyDefault = ParseLeadingAnnotations(depth + 1);
                        PatternAst body = ParsePattern(bodyDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                        return new ListPatternAst { Child = body, Line = line, Column = col };
                    }
                    case "mixed":
                    {
                        Consume();
                        Expect(TokenKind.LBrace, "'{'");
                        string? bodyDefault = ParseLeadingAnnotations(depth + 1);
                        PatternAst body = ParsePattern(bodyDefault, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                        return new MixedPatternAst { Child = body, Line = line, Column = col };
                    }
                    case "parent":
                    {
                        Consume();
                        string name = ReadPrefixName();
                        return new RefPatternAst { Name = name, IsParent = true, Line = line, Column = col };
                    }
                    case "grammar":
                    {
                        Consume();
                        Expect(TokenKind.LBrace, "'{'");
                        var grammar = new GrammarPatternAst { EffectiveBaseUri = _baseUri, Line = line, Column = col };
                        ParseGrammarBody(grammar.Starts, grammar.Defines, grammar.Includes, expectRBrace: true, initialAnnotationDefault: null, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        Expect(TokenKind.RBrace, "'}'");
                        return grammar;
                    }
                    case "external":
                    {
                        Consume();
                        string href = ReadLiteralConcat();
                        string inheritNs = _defaultNamespace;
                        if (IsKeyword("inherit"))
                        {
                            Consume();
                            Expect(TokenKind.Equals, "'='");
                            string pfx = ReadPrefixName();
                            if (!_namespaces.TryGetValue(pfx, out string? resolved))
                                throw Error($"Unbound namespace prefix '{pfx}' in external inherit clause.", _current.Line, _current.Column);
                            inheritNs = resolved;
                        }
                        (ReadOnlyMemory<byte> bytes, string effectiveUri) = RelaxNgXmlParser.LoadResource(href, _baseUri, _options, _activeIncludes, _includeDepth, ref loadedDocuments, ref totalBytes);
                        try
                        {
                            return Parse(DecodeUtf8(bytes.Span), _options, effectiveUri, _activeIncludes, _includeDepth + 1, ref loadedDocuments, ref totalBytes, ref patternCount, inheritNs);
                        }
                        finally
                        {
                            _activeIncludes.Remove(effectiveUri);
                        }
                    }
                    case "string" or "token":
                    {
                        Consume();
                        if (_current.Kind == TokenKind.Literal)
                        {
                            string val = ReadLiteralConcat();
                            return new ValuePatternAst
                            {
                                DatatypeLibrary = string.Empty,
                                Type = kw,
                                NamespaceUri = _defaultNamespace,
                                LexicalValue = val,
                                Line = line,
                                Column = col,
                            };
                        }
                        if (_current.Kind == TokenKind.LBrace || _current.Kind == TokenKind.Minus)
                            return ParseDataOrValue(string.Empty, kw, line, col, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        return new DataPatternAst { DatatypeLibrary = string.Empty, Type = kw, Line = line, Column = col };
                    }
                    default:
                        Consume();
                        return new RefPatternAst { Name = kw, Line = line, Column = col };
                }
            }

            throw Error($"Unexpected token '{_current.Text}' where a pattern was expected.", line, col);
        }

        private PatternAst ParseDataOrValue(
            string prefix,
            string local,
            int line,
            int col,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth, line, col);
            string library;
            if (prefix.Length == 0)
            {
                library = string.Empty;
            }
            else if (!_datatypes.TryGetValue(prefix, out string? resolved))
            {
                throw Error($"Unbound datatype prefix '{prefix}'.", line, col);
            }
            else
            {
                library = resolved;
            }

            if (_current.Kind == TokenKind.Literal)
            {
                string val = ReadLiteralConcat();
                Dictionary<string, string>? prefixes = null;
                if (string.Equals(local, "QName", StringComparison.Ordinal) ||
                    string.Equals(local, "NOTATION", StringComparison.Ordinal))
                {
                    prefixes = new Dictionary<string, string>(_namespaces, StringComparer.Ordinal);
                    if (_defaultNamespace.Length > 0)
                        prefixes.TryAdd(string.Empty, _defaultNamespace);
                }
                return new ValuePatternAst
                {
                    DatatypeLibrary = library,
                    Type = local,
                    NamespaceUri = _defaultNamespace,
                    LexicalValue = val,
                    PrefixBindings = prefixes,
                    Line = line,
                    Column = col,
                };
            }

            var data = new DataPatternAst { DatatypeLibrary = library, Type = local, Line = line, Column = col };
            if (_current.Kind == TokenKind.LBrace)
            {
                Consume();
                while (_current.Kind != TokenKind.RBrace)
                {
                    if (_current.Kind == TokenKind.Eof)
                        throw Error("Unterminated datatype parameter list.", line, col);
                    Token pName = _current;
                    if (pName.Kind is not (TokenKind.Identifier or TokenKind.EscapedIdentifier))
                        throw Error($"Expected parameter name, found '{pName.Text}'.", pName.Line, pName.Column);
                    Consume();
                    Expect(TokenKind.Equals, "'='");
                    string pVal = ReadLiteralConcat();
                    data.Params.Add(new ParamAst(pName.Text, pVal, pName.Line, pName.Column));
                }
                Expect(TokenKind.RBrace, "'}'");
            }

            if (_current.Kind == TokenKind.Minus)
            {
                Consume();
                PatternAst ex = ParsePrimary(pendingDefault: null, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                var withExcept = new DataPatternAst
                {
                    DatatypeLibrary = data.DatatypeLibrary,
                    Type = data.Type,
                    Except = ex,
                    Line = line,
                    Column = col,
                };
                withExcept.Params.AddRange(data.Params);
                return withExcept;
            }

            return data;
        }

        private NameClassAst ParseNameClass(bool isAttribute, int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            NameClassAst nc = ParsePrimaryNameClass(isAttribute, depth + 1);
            if (_current.Kind == TokenKind.Minus)
            {
                Consume();
                NameClassAst except = ParsePrimaryNameClass(isAttribute, depth + 1);
                if (nc is AnyNameClassAst any)
                    return new AnyNameClassAst { Except = except, Line = any.Line, Column = any.Column };
                if (nc is NsNameClassAst ns)
                    return new NsNameClassAst { NamespaceUri = ns.NamespaceUri, Except = except, Line = ns.Line, Column = ns.Column };
                throw Error("The '-' operator in name classes may only follow '*' or 'prefix:*'.", _current.Line, _current.Column);
            }
            if (_current.Kind != TokenKind.Pipe)
                return nc;
            var items = new List<NameClassAst> { nc };
            while (_current.Kind == TokenKind.Pipe)
            {
                Consume();
                NameClassAst next = ParsePrimaryNameClass(isAttribute, depth + 1);
                if (_current.Kind == TokenKind.Minus)
                {
                    Consume();
                    NameClassAst except = ParsePrimaryNameClass(isAttribute, depth + 1);
                    if (next is AnyNameClassAst any2)
                        next = new AnyNameClassAst { Except = except, Line = any2.Line, Column = any2.Column };
                    else if (next is NsNameClassAst ns2)
                        next = new NsNameClassAst { NamespaceUri = ns2.NamespaceUri, Except = except, Line = ns2.Line, Column = ns2.Column };
                    else
                        throw Error("The '-' operator in name classes may only follow '*' or 'prefix:*'.", _current.Line, _current.Column);
                }
                items.Add(next);
            }
            return RelaxNgXmlTextHelpers.FoldBalancedNameClass(items);
        }

        private NameClassAst ParsePrimaryNameClass(bool isAttribute, int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            int line = _current.Line;
            int col = _current.Column;
            switch (_current.Kind)
            {
                case TokenKind.Star:
                    Consume();
                    return new AnyNameClassAst { Line = line, Column = col };
                case TokenKind.NsWildcard:
                {
                    Token tok = Consume();
                    if (!_namespaces.TryGetValue(tok.Prefix, out string? uri))
                        throw Error($"Unbound namespace prefix '{tok.Prefix}' in wildcard name class.", line, col);
                    return new NsNameClassAst { NamespaceUri = uri, Line = line, Column = col };
                }
                case TokenKind.PrefixedName:
                {
                    Token tok = Consume();
                    if (!_namespaces.TryGetValue(tok.Prefix, out string? uri))
                        throw Error($"Unbound namespace prefix '{tok.Prefix}' in name '{tok.Text}'.", line, col);
                    return new ExactNameClassAst { NamespaceUri = uri, LocalName = tok.Local, Line = line, Column = col };
                }
                case TokenKind.Identifier:
                case TokenKind.EscapedIdentifier:
                {
                    Token tok = Consume();
                    return new ExactNameClassAst
                    {
                        NamespaceUri = isAttribute ? string.Empty : _defaultNamespace,
                        LocalName = tok.Text,
                        Line = line,
                        Column = col,
                    };
                }
                case TokenKind.LParen:
                {
                    Consume();
                    NameClassAst inner = ParseNameClass(isAttribute, depth + 1);
                    Expect(TokenKind.RParen, "')'");
                    return inner;
                }
                default:
                    throw Error($"Expected name class, found '{_current.Text}'.", line, col);
            }
        }

        private string? ParseLeadingAnnotations(int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            string? defaultValue = null;
            while (_current.Kind == TokenKind.LBracket)
            {
                Consume();
                while (_current.Kind != TokenKind.RBracket)
                {
                    if (_current.Kind == TokenKind.Eof)
                        throw Error("Unterminated '[' annotation block.", _current.Line, _current.Column);

                    if (_current.Kind == TokenKind.PrefixedName && PeekNext().Kind == TokenKind.Equals)
                    {
                        Token attr = Consume();
                        Consume(); // '='
                        string val = ReadLiteralConcat();
                        if (_namespaces.TryGetValue(attr.Prefix, out string? ns) &&
                            string.Equals(ns, RelaxNgConstants.CompatibilityAnnotationsNamespace, StringComparison.Ordinal) &&
                            string.Equals(attr.Local, "defaultValue", StringComparison.Ordinal))
                        {
                            defaultValue = val;
                        }
                    }
                    else
                    {
                        SkipAnnotationItem(depth + 1);
                    }
                }
                Expect(TokenKind.RBracket, "']'");
            }
            return defaultValue;
        }

        private void SkipFollowAnnotations(int depth)
        {
            while (_current.Kind == TokenKind.GtGt)
            {
                Consume();
                if (_current.Kind is TokenKind.PrefixedName or TokenKind.Identifier or TokenKind.EscapedIdentifier)
                    Consume();
                else
                    throw Error("Expected element name after '>>'.", _current.Line, _current.Column);
                SkipAnnotationBlock(depth + 1);
            }
        }

        private void SkipAnnotationBlock(int depth)
        {
            CheckDepth(depth, _current.Line, _current.Column);
            Expect(TokenKind.LBracket, "'['");
            while (_current.Kind != TokenKind.RBracket)
            {
                if (_current.Kind == TokenKind.Eof)
                    throw Error("Unterminated annotation block.", _current.Line, _current.Column);
                SkipAnnotationItem(depth + 1);
            }
            Expect(TokenKind.RBracket, "']'");
        }

        private void SkipAnnotationItem(int depth)
        {
            if (_current.Kind == TokenKind.LBracket)
            {
                SkipAnnotationBlock(depth + 1);
                return;
            }
            Consume();
        }

        private void CheckDepth(int depth, int line, int col)
        {
            if (depth > _options.MaxRecursionDepth)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Compact schema nesting depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _baseUri,
                    line,
                    col);
            }
        }

        private string ReadLiteralConcat()
        {
            if (_current.Kind != TokenKind.Literal)
                throw Error($"Expected string literal, found '{_current.Text}'.", _current.Line, _current.Column);
            string first = Consume().Text;
            if (_current.Kind != TokenKind.Tilde)
                return first;
            var sb = new StringBuilder(first);
            while (_current.Kind == TokenKind.Tilde)
            {
                Consume();
                if (_current.Kind != TokenKind.Literal)
                    throw Error($"Expected string literal after '~', found '{_current.Text}'.", _current.Line, _current.Column);
                sb.Append(Consume().Text);
            }
            return sb.ToString();
        }

        private bool IsKeyword(string kw) =>
            _current.Kind == TokenKind.Identifier && string.Equals(_current.Text, kw, StringComparison.Ordinal);

        private void CountPattern(ref int patternCount, int line, int col)
        {
            patternCount++;
            if (patternCount > _options.MaxPatterns)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema exceeded MaxPatterns ({_options.MaxPatterns})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _baseUri,
                    line,
                    col);
            }
        }

        private RelaxNgException Error(string message, int line, int col) =>
            new(message, RelaxNgErrorCode.CompactSyntaxError, _baseUri, line, col);
    }
}
