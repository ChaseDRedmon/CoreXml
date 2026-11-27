// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

namespace System.Text.Xml.Experimental.Reader;

internal sealed partial class InternalSubsetReader
{
    private void ReadNotationDeclaration(DeclarationOrigin origin)
    {
        RequireWhitespace();
        SkipWhitespace();
        string name = ReadNameToken(false, declarationName: true);
        RequireWhitespace();
        SkipWhitespace();

        string? publicId = null;
        string? systemId = null;
        string keyword = ReadName();
        if (_input.Peek() < 0) Truncated("Truncated notation external identifier keyword.");
        if (keyword == "SYSTEM")
        {
            RequireWhitespace();
            SkipWhitespace();
            systemId = ReadExternalIdLiteral(false);
        }
        else if (keyword == "PUBLIC")
        {
            RequireWhitespace();
            SkipWhitespace();
            publicId = ReadExternalIdLiteral(true);
            bool separated = _input.Peek() is ' ' or '\t' or '\r' or '\n';
            SkipWhitespace();
            if (_input.Peek() is '\'' or '"')
            {
                if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required before notation system identifier.");
                systemId = ReadExternalIdLiteral(false);
            }
            else systemId = null;
        }
        else _input.Throw(ParserErrorCode.MalformedSubset, "Notation requires SYSTEM or PUBLIC identifier.");

        SkipWhitespace();
        Expect('>');
        _notations.TryAdd(name, new DtdNotationDefinition(name, publicId, systemId, origin));
    }

    private string ReadExternalIdLiteral(bool publicId, bool retain = true)
    {
        int quote = _input.Peek();
        if (quote is not ('\'' or '"'))
        {
            if (quote < 0) Truncated("Truncated external identifier.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Quoted external identifier required.");
        }
        _input.Read();
        var value = new StringBuilder();
        bool fragment = false;
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated("Unterminated external identifier.");
            if (ch == quote)
            {
                _input.Read();
                if (fragment) _input.Throw(ParserErrorCode.MalformedSubset, "System identifier must not contain a fragment.");
                return retain ? value.ToString() : "";
            }
            if (publicId && !IsPublicIdCharacter(ch))
                _input.Throw(ParserErrorCode.MalformedSubset, "Invalid character in public identifier.");
            if (!publicId && ch == '#') fragment = true;
            ReadXmlCharacter(value);
            // Ignored DOCTYPE identifiers reuse character validation with at most one scalar retained.
            if (!retain) value.Clear();
        }
    }

    private static bool IsPublicIdCharacter(int ch) =>
        ch is ' ' or '\r' or '\n' or '-' or '\'' or '(' or ')' or '+' or ',' or '.' or '/' or ':' or '=' or '?' or ';' or '!' or '*' or '#' or '@' or '$' or '_' or '%'
        or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';

}
