// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class InternalSubsetReader
{
    private void ReadElementDeclaration(DeclarationOrigin origin)
    {
        RequireWhitespace(); SkipWhitespace();
        string name = ReadQName();
        RequireWhitespace(); SkipWhitespace();
        _inContentModel = true;
        StringBuilder? model = _elements.ContainsKey(name) ? null : new();
        DtdContentKind kind;
        if (_input.Peek() == '(')
        {
            if (_xml11ElementDeclarations && !_xml11ContentModels) RejectElementOnlyProfile();
            Expect('('); model?.Append('('); SkipWhitespace();
            if (_input.Peek() == '#') { kind = DtdContentKind.Mixed; ReadMixedContent(model); }
            else { kind = DtdContentKind.Children; ReadChildrenContent(model); }
        }
        else
        {
            string keyword = ReadName();
            if (_input.Peek() < 0) Truncated("Truncated element content keyword.");
            kind = keyword switch { "EMPTY" => DtdContentKind.Empty, "ANY" => DtdContentKind.Any, _ => (DtdContentKind)(-1) };
            if ((int)kind < 0) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid element content specification.");
            model?.Append(keyword);
        }
        SkipWhitespace(); Expect('>');
        _inContentModel = false;
        // Duplicate declarations and deterministic/instance-content checks are validity concerns.
        if (model is not null) _elements.Add(name, new DtdElementDefinition(name, kind, model.ToString(), origin));
    }

    private void ReadMixedContent(StringBuilder? model)
    {
        Expect('#');
        string keyword = ReadName();
        if (_input.Peek() < 0) Truncated("Truncated mixed-content keyword.");
        if (keyword != "PCDATA") _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content must begin with #PCDATA.");
        model?.Append("#PCDATA");
        bool hasNames = false;
        SkipWhitespace();
        while (_input.Peek() == '|')
        {
            _input.Read(); model?.Append('|'); SkipWhitespace();
            string name = ReadQName();
            model?.Append(name); hasNames = true;
            SkipWhitespace();
        }
        Expect(')'); model?.Append(')');
        if (_input.Peek() == '*') { _input.Read(); model?.Append('*'); }
        else if (hasNames)
        {
            if (_input.Peek() < 0) Truncated("Truncated mixed-content suffix.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content with element names requires '*'.");
        }
        // XML [51] permits both (#PCDATA) and (#PCDATA)*.
    }

    private void ReadChildrenContent(StringBuilder? model)
    {
        // Explicit bounded frames avoid CLR-stack recursion, even with hostile nested groups.
        var groups = new List<char> { '\0' };
        // A child is entered only while needing a particle; closing it completes that particle.
        bool needsParticle = true;
        while (groups.Count > 0)
        {
            SkipWhitespace();
            if (_input.Peek() < 0) Truncated("Truncated element content group.");
            if (needsParticle)
            {
                if (_input.Peek() == '(')
                {
                    if (groups.Count >= _contentModelDepthLimit)
                        _input.Throw(ParserErrorCode.ContentModelNestingLimit, "XML content-model nesting limit exceeded.");
                    _input.Read(); model?.Append('('); groups.Add('\0');
                    continue;
                }
                string name = ReadQName();
                model?.Append(name);
                ReadOccurrence(model);
                needsParticle = false;
                continue;
            }
            int ch = _input.Peek();
            if (ch == ')')
            {
                _input.Read(); model?.Append(')'); groups.RemoveAt(groups.Count - 1);
                ReadOccurrence(model);
                needsParticle = false;
            }
            else if (ch is ',' or '|')
            {
                if (groups[^1] != '\0' && groups[^1] != ch)
                    _input.Throw(ParserErrorCode.MalformedSubset, "Choice and sequence separators cannot mix within a group.");
                groups[^1] = (char)ch;
                _input.Read(); model?.Append((char)ch);
                needsParticle = true;
            }
            else _input.Throw(ParserErrorCode.MalformedSubset, "Expected a content-model separator or closing parenthesis.");
        }
    }

    private void ReadOccurrence(StringBuilder? model)
    {
        RejectContentModelParameterReference();
        if (_input.Peek() is '?' or '*' or '+')
        {
            char occurrence = (char)_input.Read();
            model?.Append(occurrence);
        }
    }
}
