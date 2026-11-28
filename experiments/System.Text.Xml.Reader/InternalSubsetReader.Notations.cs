// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class InternalSubsetReader
{
    private void ReadNotationDeclaration(DeclarationOrigin origin)
    {
        RequireWhitespace();
        SkipWhitespace();
        string name = ReadNameToken(false, NameTokenContext.Declaration);
        RequireWhitespace();
        SkipWhitespace();

        bool retain = !_notations.ContainsKey(name);
        string? publicId = null;
        string? systemId = null;
        string keyword = ReadName();
        if (_input.Peek() < 0) Truncated("Truncated notation external identifier keyword.");
        if (keyword == "SYSTEM")
        {
            RequireWhitespace();
            SkipWhitespace();
            systemId = ReadExternalIdLiteral(false, retain);
        }
        else if (keyword == "PUBLIC")
        {
            RequireWhitespace();
            SkipWhitespace();
            publicId = ReadExternalIdLiteral(true, retain);
            bool separated = _input.Peek() is ' ' or '\t' or '\r' or '\n';
            SkipWhitespace();
            if (_input.Peek() is '\'' or '"')
            {
                if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required before notation system identifier.");
                systemId = ReadExternalIdLiteral(false, retain);
            }
            else systemId = null;
        }
        else _input.Throw(ParserErrorCode.MalformedSubset, "Notation requires SYSTEM or PUBLIC identifier.");

        SkipWhitespace();
        Expect('>');
        if (retain) _notations.Add(name, new DtdNotationDefinition(name, publicId, systemId, origin));
    }

    private string ReadExternalIdLiteral(bool publicId, bool retain)
    {
        int quote = _input.Peek();
        if (quote is not ('\'' or '"'))
        {
            if (quote < 0) Truncated("Truncated external identifier.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Quoted external identifier required.");
        }
        _input.Read();
        var value = retain ? new StringBuilder() : null;
        bool fragment = false;
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated("Unterminated external identifier.");
            if (ch == quote)
            {
                _input.Read();
                if (fragment) _input.Throw(ParserErrorCode.SystemIdentifierFragment, "System identifier must not contain a fragment.");
                return value?.ToString() ?? string.Empty;
            }
            if (publicId && !IsPublicIdCharacter(ch))
                _input.Throw(ParserErrorCode.MalformedSubset, "Invalid character in public identifier.");
            if (!publicId && ch == '#') fragment = true;
            ReadXmlCharacter(value);
        }
    }

    private static bool IsPublicIdCharacter(int ch) =>
        ch is ' ' or '\r' or '\n' or '-' or '\'' or '(' or ')' or '+' or ',' or '.' or '/' or ':' or '=' or '?' or ';' or '!' or '*' or '#' or '@' or '$' or '_' or '%'
        or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';

}
