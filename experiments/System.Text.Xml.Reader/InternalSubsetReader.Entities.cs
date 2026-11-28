// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class InternalSubsetReader
{
    // XML [75]: unlike NOTATION PUBLIC, PUBLIC here requires a system literal.
    internal (string? PublicId, string SystemId) ReadRequiredExternalIdentifier(string identifierKind, bool retain)
    {
        RequireWhitespace();
        SkipWhitespace();
        string? publicId = null;
        if (identifierKind == "PUBLIC")
        {
            publicId = ReadExternalIdLiteral(true, retain);
            RequireWhitespace();
            SkipWhitespace();
        }
        string systemId = ReadExternalIdLiteral(false, retain);
        return (publicId, systemId);
    }

    // XML [73]-[76]. Identifiers are inert metadata; PushEntity alone authorizes expansion.
    private void ReadExternalEntityDeclaration(string name, bool parameter, string identifierKind, DeclarationOrigin origin)
    {
        var key = (name, parameter);
        bool retain = !_entities.ContainsKey(key);
        var (publicId, systemId) = ReadRequiredExternalIdentifier(identifierKind, retain);
        string? notationName = null;
        bool separated = _input.Peek() is ' ' or '\t' or '\r' or '\n';
        SkipWhitespace();
        if (_input.Peek() != '>')
        {
            if (_input.Peek() < 0) Truncated("Truncated external entity declaration.");
            if (parameter) _input.Throw(ParserErrorCode.MalformedSubset, "Parameter entities cannot have NDATA declarations.");
            if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required before NDATA.");
            string keyword = ReadName();
            if (_input.Peek() < 0 && "NDATA".StartsWith(keyword, StringComparison.Ordinal))
                Truncated("Truncated NDATA keyword.");
            if (keyword != "NDATA") _input.Throw(ParserErrorCode.MalformedSubset, "Expected NDATA or declaration end.");
            RequireWhitespace();
            SkipWhitespace();
            notationName = ReadNameToken(false, NameTokenContext.NDataNotation);
            SkipWhitespace();
        }
        Expect('>');
        // XML §4.6 requires ALL five predefined general entities to be internal, even on duplicates.
        if (!parameter && PredefinedCharacter(name) is not null)
            _input.Throw(ParserErrorCode.MalformedSubset, "Predefined general entities must be internal.");
        if (retain)
            _entities.Add(key, new EntityDefinition(name, parameter, "",
                origin.Location.BaseUri, origin.Location.Line, origin.Location.Column, origin, publicId, systemId, notationName));
    }
}
