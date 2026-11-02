// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Collections.ObjectModel;

namespace System.Text.Xml.Experimental.Reader;

// Grammar profile adapted from the pinned runtime DtdParser routines for whitespace,
// entity declarations, names, and parameter-entity references; deliberately not a full DTD parser.
internal sealed partial class InternalSubsetReader(ParserInput input,
    Action<string, SourceLocation>? onComment = null,
    Action<string, string, SourceLocation>? onProcessingInstruction = null)
{
    private readonly ParserInput _input = input ?? throw new ArgumentNullException(nameof(input));
    private readonly Action<string, SourceLocation>? _onComment = onComment;
    private readonly Action<string, string, SourceLocation>? _onProcessingInstruction = onProcessingInstruction;
    private readonly Dictionary<(string Name, bool IsParameter), EntityDefinition> _entities = new();
    private bool _read;

    internal IReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition> ReadAll()
    {
        if (_read || _input.State != ParserInputState.Active)
            throw new InvalidOperationException("Subset reader can only be read once from active input.");
        _read = true;
        while (true)
        {
            SkipWhitespace();
            int ch = _input.Peek();
            if (ch < 0)
            {
                // Entry/exit at top-level only acts as XML §4.4.8 separating space.
                // No token may join parent text; synthetic separators do not consume quota.
                if (_input.InEntity) { _input.PopEntity(); continue; }
                return new ReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition>(_entities);
            }
            if (ch == '<') { ReadDeclaration(); continue; }
            if (ch == '%') { ExpandReference(); continue; }
            _input.Unsupported("Unsupported internal subset construct.");
        }
    }

    private void SkipWhitespace()
    {
        while (_input.Peek() is ' ' or '\t' or '\r' or '\n') _input.Read();
    }

    private void ReadDeclaration()
    {
        var markupOrigin = _input.Location;
        Expect('<');
        if (_input.Peek() == '?') { _input.Read(); ReadProcessingInstruction(markupOrigin); return; }
        Expect('!');
        if (_input.Peek() == '-') { ReadComment(markupOrigin); return; }
        if (_input.Peek() == '[') _input.Unsupported("Conditional sections are unsupported in this internal-only profile.");
        string keyword = ReadName();
        if (keyword != "ENTITY")
        {
            if (_input.Peek() < 0 && "ENTITY".StartsWith(keyword, StringComparison.Ordinal)) Truncated("Truncated ENTITY declaration keyword.");
            _input.Unsupported("Only ENTITY declarations are supported.");
        }
        RequireWhitespace(); SkipWhitespace();
        bool parameter = false;
        if (_input.Peek() == '%')
        {
            _input.Read(); RequireWhitespace(); SkipWhitespace(); parameter = true;
        }
        var name = ReadName();
        RequireWhitespace(); SkipWhitespace();
        int quote = _input.Peek();
        if (quote < 0) Truncated("Truncated entity declaration.");
        if (quote is not ('\'' or '"'))
        {
            if (ReadName() is "SYSTEM" or "PUBLIC") _input.RejectExternal();
            _input.Unsupported("Only quoted internal entity declarations are supported.");
        }
        _input.Read();
        var origin = _input.Location;
        var value = new System.Text.StringBuilder();
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated("Unterminated entity value.");
            if (ch == quote) { _input.Read(); break; }
            // XML §2.8 WFC: applies also to declarations supplied by internal PE frames.
            if (ch == '%') _input.Throw(ParserErrorCode.MalformedSubset, "Parameter references cannot occur within internal-subset declarations.");
            if (ch == '&') ReadValueReference(value);
            else ReadXmlCharacter(value);
        }
        SkipWhitespace(); Expect('>');
        _entities.TryAdd((name, parameter), new EntityDefinition(name, parameter, value.ToString(), origin.BaseUri, origin.Line, origin.Column));
    }

    // XML [66]-[68], §4.4.7 and §4.5: decode CharRef now, bypass general references.
    private void ReadValueReference(System.Text.StringBuilder value)
    {
        Expect('&');
        if (_input.Peek() != '#')
        {
            string name = ReadName();
            Expect(';');
            value.Append('&').Append(name).Append(';');
            return;
        }

        _input.Read();
        int radix = 10;
        if (_input.Peek() == 'x') { _input.Read(); radix = 16; }
        int scalar = 0;
        bool hasDigit = false;
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated("Truncated character reference.");
            int digit = ch is >= '0' and <= '9' ? ch - '0'
                : radix == 16 && ch is >= 'a' and <= 'f' ? ch - 'a' + 10
                : radix == 16 && ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : -1;
            if (digit < 0) break;
            if (scalar > (0x10FFFF - digit) / radix)
                _input.Throw(ParserErrorCode.MalformedSubset, "Character reference exceeds the Unicode range.");
            scalar = scalar * radix + digit;
            hasDigit = true;
            _input.Read();
        }
        if (!hasDigit) _input.Throw(ParserErrorCode.MalformedSubset, "Character reference requires digits.");
        Expect(';');
        if (!IsXmlCharacter(scalar)) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML character reference.");
        // This character is not rescanned as syntax or subjected to source EOL normalization.
        value.Append(char.ConvertFromUtf32(scalar));
    }

    private void ReadXmlCharacter(System.Text.StringBuilder value)
    {
        int ch = _input.Read();
        if (ch < 0) Truncated("Truncated XML token.");
        if (ch == '\r' && !_input.EolNormalized)
        {
            if (_input.Peek() == '\n') _input.Read();
            value.Append('\n');
        }
        else if (char.IsHighSurrogate((char)ch))
        {
            int low = _input.Peek();
            if (low < 0) Truncated("Truncated XML surrogate pair.");
            if (!char.IsLowSurrogate((char)low)) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML surrogate pair.");
            value.Append((char)ch).Append((char)_input.Read());
        }
        else if (IsXmlCharacter(ch)) value.Append((char)ch);
        else _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML character.");
    }

    private static bool IsXmlCharacter(int ch) =>
        ch is '\t' or '\n' or '\r' or >= 0x20 and <= 0xD7FF or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF;

    private void ExpandReference()
    {
        _input.Read();
        var name = ReadName();
        if (_input.Peek() < 0) Truncated("Truncated parameter entity reference.");
        Expect(';');
        if (!_entities.TryGetValue((name, true), out var entity)) _input.Throw(ParserErrorCode.MalformedSubset, $"Undefined parameter entity '{name}'.");
        _input.PushEntity(entity);
    }

    private string ReadName()
    {
        int ch = _input.Peek();
        if (ch < 0) Truncated("Truncated entity name.");
        // ponytail: ASCII name profile only; use the shared XML5 scalar classifier when broader grammar lands.
        if (ch > 127) _input.Unsupported("Non-ASCII entity names are unsupported.");
        if (!IsNameStart(ch)) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid entity name.");
        var name = new System.Text.StringBuilder();
        while ((ch = _input.Peek()) >= 0 && ch <= 127 && IsNameChar(ch)) name.Append((char)_input.Read());
        if (ch > 127) _input.Unsupported("Non-ASCII entity names are unsupported.");
        return name.ToString();
    }

    private static bool IsNameStart(int ch) => ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
    private static bool IsNameChar(int ch) => IsNameStart(ch) || ch is >= '0' and <= '9' or '-' or '.';

    private void RequireWhitespace()
    {
        if (_input.Peek() is not (' ' or '\t' or '\r' or '\n'))
        {
            if (_input.Peek() < 0) Truncated("Truncated entity declaration.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required in entity declaration.");
        }
    }

    private void Expect(char expected)
    {
        int actual = _input.Peek();
        if (actual < 0) Truncated("Truncated entity declaration.");
        if (actual != expected) _input.Throw(ParserErrorCode.MalformedSubset, $"Expected '{expected}'.");
        _input.Read();
    }

    private void Truncated(string message) => _input.Throw(ParserErrorCode.TruncatedToken, message);
}
