// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Globalization;

namespace System.Text.Xml.Experimental.Reader;

// Grammar profile adapted from the pinned runtime DtdParser routines for whitespace,
// entity declarations, names, and parameter-entity references; deliberately not a full DTD parser.
internal sealed partial class InternalSubsetReader(ParserInput input,
    Action<string, SourceLocation>? onComment = null,
    Action<string, string, SourceLocation>? onProcessingInstruction = null,
    int contentModelDepthLimit = 64)
{
    private readonly ParserInput _input = input ?? throw new ArgumentNullException(nameof(input));
    private readonly Action<string, SourceLocation>? _onComment = onComment;
    private readonly Action<string, string, SourceLocation>? _onProcessingInstruction = onProcessingInstruction;
    private readonly Dictionary<(string Name, bool IsParameter), EntityDefinition> _entities = new();
    private readonly Dictionary<(string ElementName, string Name), DtdAttributeDefinition> _attributes = new();
    private readonly Dictionary<string, DtdElementDefinition> _elements = new();
    private readonly Dictionary<string, DtdNotationDefinition> _notations = new();
    private readonly List<(string Name, SourceLocation Location, bool IsInParameterEntity)> _entityValueReferences = new();
    private readonly int _contentModelDepthLimit = contentModelDepthLimit is >= 1 and <= 1024
        ? contentModelDepthLimit : throw new ArgumentOutOfRangeException(nameof(contentModelDepthLimit));
    private bool _read, _hasParameterEntityReferences;

    internal IReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition> ReadAll() => ReadModel().Entities;

    // WFC publication assumes a complete internal subset with PE references admitted by this reader.
    // Preloaded ParserInput fragments do not establish whole-document PE history.
    internal DtdModel ReadModel(bool stopAtEndBracket = false, bool standalone = false)
    {
        if (_read || _input.State != ParserInputState.Active)
            throw new InvalidOperationException("Subset reader can only be read once from active input.");
        _read = true;
        long subsetEntityId = _input.Location.EntityId;
        while (true)
        {
            SkipWhitespace();
            int ch = _input.Peek();
            if (ch < 0)
            {
                // Entry/exit at top-level only acts as XML §4.4.8 separating space.
                // No token may join parent text; synthetic separators do not consume quota.
                if (_input.InEntity && (!stopAtEndBracket || _input.Location.EntityId != subsetEntityId))
                { _input.PopEntity(); continue; }
                if (stopAtEndBracket) Truncated("Unterminated DOCTYPE internal subset.");
                return PublishModel(standalone);
            }
            if (stopAtEndBracket && ch == ']' && _input.Location.EntityId == subsetEntityId)
                return PublishModel(standalone);
            if (ch == '<') { ReadDeclaration(); continue; }
            if (ch == '%') { ExpandReference(); continue; }
            _input.Throw(ParserErrorCode.MalformedSubset, "Invalid internal subset token.");
        }
    }

    private DtdModel PublishModel(bool standalone)
    {
        // XML §4.4.9/§4.1: inspect recognized tokens, including losing declarations and forward targets.
        // Replacement text cannot be scanned here: CharRef-produced '&' is not syntax in this pass.
        bool documentScope = standalone || !_hasParameterEntityReferences;
        foreach (var reference in _entityValueReferences)
        {
            if (!_entities.TryGetValue((reference.Name, false), out var target))
            {
                if (documentScope && !reference.IsInParameterEntity && PredefinedCharacter(reference.Name) is null)
                    _input.Throw(ParserErrorCode.MalformedSubset, standalone
                        ? $"Standalone EntityValue references undeclared entity '{reference.Name}'."
                        : $"EntityValue references undeclared entity '{reference.Name}' in an internal subset without parameter entity references.", reference.Location);
                continue;
            }
            if (target.IsUnparsed)
                _input.Throw(ParserErrorCode.MalformedSubset,
                    $"EntityValue cannot reference unparsed entity '{reference.Name}'.", reference.Location);
            if (standalone && !reference.IsInParameterEntity && PredefinedCharacter(reference.Name) is null &&
                target.Origin?.IsExternalMarkupDeclaration == true)
                _input.Throw(ParserErrorCode.MalformedSubset,
                    $"Standalone EntityValue cannot reference entity '{reference.Name}' declared in a parameter entity.", reference.Location);
        }
        _entityValueReferences.Clear();
        return new DtdModel(_entities, _attributes, _elements, _notations, _hasParameterEntityReferences);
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
        if (_input.Peek() == '[') _input.Throw(ParserErrorCode.MalformedSubset, "Conditional sections are forbidden in an internal subset.");
        string keyword = ReadName();
        var declarationOrigin = new DeclarationOrigin(markupOrigin, _input.InParameterEntity);
        if (keyword == "ATTLIST") { ReadAttlistDeclaration(declarationOrigin); return; }
        if (keyword == "ELEMENT") { ReadElementDeclaration(declarationOrigin); return; }
        if (keyword == "NOTATION") { ReadNotationDeclaration(declarationOrigin); return; }
        if (keyword != "ENTITY")
        {
            if (_input.Peek() < 0 && ("ENTITY".StartsWith(keyword, StringComparison.Ordinal) ||
                "ATTLIST".StartsWith(keyword, StringComparison.Ordinal) ||
                "ELEMENT".StartsWith(keyword, StringComparison.Ordinal) ||
                "NOTATION".StartsWith(keyword, StringComparison.Ordinal))) Truncated("Truncated DTD declaration keyword.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Invalid DTD declaration keyword.");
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
            string identifierKind = ReadName();
            if (_input.Peek() < 0 && ("SYSTEM".StartsWith(identifierKind, StringComparison.Ordinal) ||
                "PUBLIC".StartsWith(identifierKind, StringComparison.Ordinal))) Truncated("Truncated external identifier keyword.");
            if (identifierKind is not ("SYSTEM" or "PUBLIC"))
                _input.Throw(ParserErrorCode.MalformedSubset, "Entity requires a quoted value or external identifier.");
            ReadExternalEntityDeclaration(name, parameter, identifierKind, declarationOrigin);
            return;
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
        string replacement = value.ToString();
        if (!parameter) VerifyPredefinedDeclaration(name, replacement);
        _entities.TryAdd((name, parameter), new EntityDefinition(name, parameter, replacement,
            origin.BaseUri, origin.Line, origin.Column, declarationOrigin));
    }

    // XML [66]-[68], §4.4.7 and §4.5: decode CharRef now; bypass general refs in EntityValue.
    internal void ReadValueReference(System.Text.StringBuilder value, EntityReferenceContext context = EntityReferenceContext.EntityValue)
    {
        var location = _input.Location;
        Expect('&');
        if (_input.Peek() != '#')
        {
            string name = ReadName();
            Expect(';');
            if (context == EntityReferenceContext.EntityValue)
            {
                _entityValueReferences.Add((name, location, _input.InParameterEntity));
                value.Append('&').Append(name).Append(';');
            }
            else if (PredefinedCharacter(name) is char character) value.Append(character);
            else
            {
                if (!_entities.TryGetValue((name, false), out var entity))
                {
                    var reference = new UnresolvedEntityReference(name, context, location,
                        _hasParameterEntityReferences, _input.InParameterEntity);
                    string kind = context == EntityReferenceContext.Content ? "content" : "attribute-value";
                    _input.Throw(ParserErrorCode.MalformedSubset, $"Undefined {kind} entity '{name}'.", location,
                        unresolvedReference: reference);
                }
                _input.PushEntity(entity);
            }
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

    private static char? PredefinedCharacter(string name) => name switch
    {
        "lt" => '<', "gt" => '>', "amp" => '&', "apos" => '\'', "quot" => '"', _ => null
    };

    private void VerifyPredefinedDeclaration(string name, string replacement)
    {
        if (PredefinedCharacter(name) is not char expected) return;
        if (name is not ("lt" or "amp") && replacement.Length == 1 && replacement[0] == expected) return;
        if (replacement.StartsWith("&#", StringComparison.Ordinal) && replacement.EndsWith(';'))
        {
            var digits = replacement.AsSpan(2, replacement.Length - 3);
            bool hex = digits.StartsWith("x", StringComparison.Ordinal);
            if (hex) digits = digits[1..];
            if (int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out int scalar) && scalar == expected) return;
        }
        _input.Throw(ParserErrorCode.MalformedSubset, $"Invalid declaration of predefined entity '{name}'.");
    }

    internal void ReadXmlCharacter(System.Text.StringBuilder value)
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
        _hasParameterEntityReferences = true;
    }

    // Namespace-aware Name contexts use NCName; QName adds its one separator separately.
    internal string ReadName() => ReadNameToken(false);

    private string ReadNameToken(bool nmtoken)
    {
        var name = new System.Text.StringBuilder();
        while (true)
        {
            int scalar = _input.Peek();
            if (scalar < 0)
            {
                if (name.Length == 0) Truncated("Truncated XML name.");
                return name.ToString();
            }
            int high = -1;
            if (scalar is >= 0xD800 and <= 0xDBFF)
            {
                high = _input.Read();
                int low = _input.Peek();
                if (low < 0) Truncated("Truncated XML name surrogate pair.");
                if (!char.IsLowSurrogate((char)low))
                    _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML name surrogate pair.");
                scalar = char.ConvertToUtf32((char)high, (char)low);
            }
            bool allowed = nmtoken ? XmlNameCharacters.IsCharacter(scalar)
                : scalar != ':' && (name.Length == 0 ? XmlNameCharacters.IsStart(scalar) : XmlNameCharacters.IsCharacter(scalar));
            if (!allowed)
            {
                if (name.Length == 0 || scalar >= 0x80)
                    _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML name character.");
                return name.ToString();
            }
            if (high >= 0) name.Append((char)high).Append((char)_input.Read());
            else name.Append((char)_input.Read());
        }
    }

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
